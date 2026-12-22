using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Media;
using System.Threading;
using System.Timers;
using System.Windows.Forms;
using TradingPlatform.BusinessLayer;
using TradingPlatform.BusinessLayer.Chart;
using TradingPlatform.BusinessLayer.Native;

namespace VelocityHub
{
	public class VelocityHubIndicator : Indicator
	{
		private class OptionsMetricSnapshot
		{
			public DateTime TimestampUtc;

			public double KineticCall;

			public double KineticPut;

			public double DexCall;

			public double DexPut;

			public double VannaCall;

			public double VannaPut;

			public double KineticEma;

			public double DexEma;

			public double VannaEma;
		}

		// =========================================================================
		// CAMPOS INTERNOS — Organizados según los 6 bloques de configuración
		// =========================================================================

		// 1. General y Modo del HUD
		private bool _floatingHud;
		private bool _floatingHudTopMost = true;
		private Thread _floatingHudThread;
		private FloatingHudForm _floatingForm;
		private volatile bool _isStartingFloatingHud;
		private static readonly object s_FloatingHudGlobalLock = new object();

		// 2. Flujo de Cinta (Fila 1)
		private readonly Queue<Tuple<DateTime, double, double>> _tapeTicksQueue = new Queue<Tuple<DateTime, double, double>>();
		private readonly object _dataLock = new object();
		private Symbol _subscribedSymbol;
		private string _lastKnownSymbolName = "";

		// SPEC-024: estado independiente por activo (cadena 0DTE ATM +/- 15). Protegido por lock (_dataLock).
		private class AssetChain
		{
			public string Name;
			public InstrumentPreset Preset;
			public string RtdUnderlying;
			public double CurrentAtmStrike;
			public bool IsChainSubscribed;
			public bool IsBaselineEstablished;
			public DateTime ChainSubscribedUtc = DateTime.MinValue;
			public readonly List<(string callSym, string putSym)> StrikePairs = new List<(string, string)>();
			public readonly Queue<OptionsMetricSnapshot> Snapshots = new Queue<OptionsMetricSnapshot>();
			public OptionsMetricSnapshot Latest = new OptionsMetricSnapshot();
		}

		// 3. Opciones 0DTE (Fila 2)
		private TosRtdClient _rtdClient;
		private readonly List<AssetChain> _chains = new List<AssetChain>();
		private System.Timers.Timer _optionsPollTimer;

		// 4. Alertas y Sonido
		private DateTime _lastVel1AlertUtc;
		private DateTime _lastVel2AlertUtc;
		private DateTime _lastConfluenceAlertUtc;
		private bool _vel1Armed = true;
		private bool _vel2Armed = true;
		private bool _confluenceArmed = true;
		private bool _isBullishConfluenceRetained;
		private bool _isBearishConfluenceRetained;
		private static string s_quantowerDefaultAlertPath;
		private static bool s_quantowerDefaultAlertResolved;

		// 5. Tamaño y Posición del HUD
		private RectangleF _hudBounds;
		internal volatile bool _isDraggingHud;
		private PointF _dragOffset;
		private PointF _dragStartPos;
		private bool _hasMovedDragging;
		private DateTime _lastHudClickTime = DateTime.MinValue;
		private PointF _lastHudClickPos = PointF.Empty;
		private float? _customHudX;
		private float? _customHudY;

		// =========================================================================
		// 1. General y Modo del HUD (SortIndex 10..19)
		// =========================================================================
		[InputParameter("Mostrar Fila Opciones (0DTE Flow)", 11, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public bool ShowOptionsRow { get; set; } = true;

		[InputParameter("Modo Flotante (Fuera del Gráfico)", 12)]
		public bool FloatingHud
		{
			get => _floatingHud;
			set
			{
				_floatingHud = value;
				SyncFloatingHudState();
			}
		}

		[InputParameter("Flotante Siempre Visible (TopMost)", 13)]
		public bool FloatingHudTopMost
		{
			get => _floatingHudTopMost;
			set
			{
				_floatingHudTopMost = value;
				if (_floatingForm != null && !_floatingForm.IsDisposed)
				{
					_floatingForm.UpdateTopMost(value);
				}
			}
		}

		// =========================================================================
		// 2. Flujo de Cinta - Fila 1 (SortIndex 20..49)
		// =========================================================================
		[InputParameter("Intervalo Delta (s)", 20, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudDeltaInterval { get; set; } = 5;

		[InputParameter("Intervalo Velocity 1 (s)", 21, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudVelocityInterval { get; set; } = 15;

		[InputParameter("Intervalo Velocity 2 (s)", 22, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudVelocityInterval2 { get; set; } = 60;

		// =========================================================================
		// 3. Opciones 0DTE - Fila 2 (SortIndex 50..69)
		// =========================================================================
		[InputParameter("Símbolo Subyacente", 50, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public string GexUnderlying { get; set; } = "SPX";

		[InputParameter("Activo 2 (opcional)", 55, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public string GexUnderlying2 { get; set; } = "QQQ";

		[InputParameter("Activo 3 (opcional)", 56, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public string GexUnderlying3 { get; set; } = "SPY";

		[InputParameter("Activo 4 (opcional)", 57, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public string GexUnderlying4 { get; set; } = "";

		[InputParameter("Intervalo KINETIC (s)", 51, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int KineticIntervalSeconds { get; set; } = 15;

		[InputParameter("Intervalo DEX (s)", 53, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int DexIntervalSeconds { get; set; } = 15;

		[InputParameter("Intervalo VANNA (s)", 54, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int VannaIntervalSeconds { get; set; } = 15;

		// =========================================================================
		// 4. Alertas y Sonido (SortIndex 70..109)
		// =========================================================================
		[InputParameter("V1: Habilitar Alerta", 70, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public bool EnableHudVelocityAlert1 { get; set; }

		[InputParameter("V1: Umbral de Volumen", 71, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudVelocityAlertThreshold1 { get; set; } = 5000;

		public string HudVelocityAlertCustomSound1 { get; set; } = "";

		[InputParameter("V2: Habilitar Alerta", 80, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public bool EnableHudVelocityAlert2 { get; set; }

		[InputParameter("V2: Umbral de Volumen", 81, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudVelocityAlertThreshold2 { get; set; } = 15000;

		public string HudVelocityAlertCustomSound2 { get; set; } = "";

		[InputParameter("Confluencia: Habilitar Alerta", 90, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public bool EnableConfluenceAlert { get; set; }

		[InputParameter("Confluencia: % Mínimo de Flujo", 91, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int ConfluenceThreshold { get; set; } = 80;

		[InputParameter("Confluencia: % Retención (Banda)", 92, 60.0, 75.0, 5.0, 0, null)]
		public int ConfluenceRetentionThreshold { get; set; } = 70;

		[InputParameter("Confluencia: Delta Mínimo", 93, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int ConfluenceMinDelta { get; set; } = 200;

		[InputParameter("Confluencia: Exigir Alto Vol V1", 94, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public bool ConfluenceRequiresVolume { get; set; } = true;

		public string ConfluenceAlertCustomSound { get; set; } = "";

		[InputParameter("Alertas: Cooldown (s)", 96, 1.0, 300.0, 1.0, 0, null)]
		public int AlertCooldownSeconds { get; set; } = 5;

		[InputParameter("Alertas: Destello Visual en HUD", 97, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public bool EnableHudAlertFlash { get; set; } = true;

		// =========================================================================
		// 5. Tamaño y Posición del HUD (SortIndex 110..129)
		// =========================================================================
		[InputParameter("Escala", 110, 0.5, 1.0, 0.05, 2, null)]
		public double HudScale { get; set; } = 0.70;

		[InputParameter("Ancho (Px)", 111, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudWidth { get; set; } = 480;

		[InputParameter("Alto (Px)", 112, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudHeight { get; set; } = 150;

		[InputParameter("Opacidad (0-100)", 113, 0.0, 100.0, 5.0, 2, null)]
		public int HudOpacity { get; set; } = 85;

		[InputParameter("Margen X (Derecha)", 114, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudMarginX { get; set; } = 450;

		[InputParameter("Margen Y (Abajo)", 115, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudMarginY { get; set; } = 290;

		public int CustomHudX { get; set; } = -1;

		public int CustomHudY { get; set; } = -1;

		public int FloatingHudX { get; set; } = -1;

		public int FloatingHudY { get; set; } = -1;

		// =========================================================================
		// 6. Colores y Tema Visual (SortIndex 130..149)
		// =========================================================================
		[InputParameter("Fondo Dinámico (Camaleón)", 130, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public bool EnableDynamicBackground { get; set; } = true;

		[InputParameter("Color Fondo Base", 131, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color HudBgColor { get; set; } = Color.FromArgb(220, 12, 14, 18);

		[InputParameter("Color Borde", 132, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color BorderColor { get; set; } = Color.FromArgb(173, 173, 173);

		[InputParameter("Color Separadores", 133, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color SeparatorColor { get; set; } = Color.FromArgb(255, 255, 255);

		[InputParameter("Color Positivo (Ask)", 134, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color AskColor { get; set; } = Color.FromArgb(190, 0, 150, 255);

		[InputParameter("Color Negativo (Bid)", 135, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color BidColor { get; set; } = Color.FromArgb(190, 255, 50, 50);

		[InputParameter("Color Texto Vol 1", 136, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color Vol1Color { get; set; } = Color.White;

		[InputParameter("Color Texto Vol 2", 137, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color Vol2Color { get; set; } = Color.FromArgb(255, 200, 50);

		[InputParameter("Color Etiquetas (Ej: DELTA)", 139, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color LabelColor { get; set; } = Color.DarkGray;

		[InputParameter("Color Tiempos (Ej: 60s)", 140, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color TimeColor { get; set; } = Color.WhiteSmoke;

		public override string ShortName => "VelocityHubSG";

		public override IList<SettingItem> Settings
		{
			get
			{
				IList<SettingItem> settings = base.Settings;

				var groupTape = new SettingItemSeparatorGroup("1. Flujo de Cinta (Fila 1)", -1050);
				var groupOptions = new SettingItemSeparatorGroup("2. Opciones 0DTE (Fila 2)", -1040);
				var groupAlerts = new SettingItemSeparatorGroup("3. Alertas y Sonido", -1030);
				var groupLayout = new SettingItemSeparatorGroup("4. Tamaño y Posición del HUD", -1020);
				var groupColors = new SettingItemSeparatorGroup("5. Colores y Tema Visual", -1010);

				// Identificar el SeparatorGroup por defecto que Quantower asigna a los [InputParameter] (SortIndex = -1000)
				SettingItem firstOwnInput = settings.FirstOrDefault((SettingItem item) => item.Name == "Mostrar Fila Opciones (0DTE Flow)");
				SettingItemSeparatorGroup defaultInputGroup = firstOwnInput?.SeparatorGroup;

				foreach (SettingItem item in settings)
				{
					// Solo reasignar los [InputParameter] propios del indicador; no alterar VER (-999) ni Timeframe visibility (1000)
					if (defaultInputGroup != null && ReferenceEquals(item.SeparatorGroup, defaultInputGroup))
					{
						if (item.SortIndex >= 10 && item.SortIndex < 20)
							item.SeparatorGroup = null;
						else if (item.SortIndex >= 20 && item.SortIndex < 50)
							item.SeparatorGroup = groupTape;
						else if (item.SortIndex >= 50 && item.SortIndex < 70)
							item.SeparatorGroup = groupOptions;
						else if (item.SortIndex >= 70 && item.SortIndex < 110)
							item.SeparatorGroup = groupAlerts;
						else if (item.SortIndex >= 110 && item.SortIndex < 130)
							item.SeparatorGroup = groupLayout;
						else if (item.SortIndex >= 130 && item.SortIndex < 160)
							item.SeparatorGroup = groupColors;
					}
				}

				settings.Add(new SettingItemFile("HudVelocityAlertCustomSound1", HudVelocityAlertCustomSound1, "WAV Files (*.wav)|*.wav")
				{
					Text = "V1: Archivo de Sonido (.wav)",
					SortIndex = 72,
					SeparatorGroup = groupAlerts,
					Description = "Archivo .wav personalizado. Si se deja vacío, reproduce el sonido nativo de Quantower o del sistema."
				});
				settings.Add(new SettingItemFile("HudVelocityAlertCustomSound2", HudVelocityAlertCustomSound2, "WAV Files (*.wav)|*.wav")
				{
					Text = "V2: Archivo de Sonido (.wav)",
					SortIndex = 82,
					SeparatorGroup = groupAlerts,
					Description = "Archivo .wav personalizado. Si se deja vacío, reproduce el sonido nativo de Quantower o del sistema."
				});
				settings.Add(new SettingItemFile("ConfluenceAlertCustomSound", ConfluenceAlertCustomSound, "WAV Files (*.wav)|*.wav")
				{
					Text = "Confluencia: Archivo de Sonido (.wav)",
					SortIndex = 95,
					SeparatorGroup = groupAlerts,
					Description = "Archivo .wav personalizado. Si se deja vacío, reproduce el sonido nativo de Quantower o del sistema."
				});

				settings.Add(new SettingItemInteger("CustomHudX", CustomHudX) { VisibilityMode = VisibilityMode.Hidden });
				settings.Add(new SettingItemInteger("CustomHudY", CustomHudY) { VisibilityMode = VisibilityMode.Hidden });
				settings.Add(new SettingItemInteger("FloatingHudX", FloatingHudX) { VisibilityMode = VisibilityMode.Hidden });
				settings.Add(new SettingItemInteger("FloatingHudY", FloatingHudY) { VisibilityMode = VisibilityMode.Hidden });

				return settings;
			}
			set
			{
				base.Settings = value;
				SettingItem sound1Item = value.FirstOrDefault((SettingItem item) => item.Name == "HudVelocityAlertCustomSound1");
				if (sound1Item != null)
				{
					HudVelocityAlertCustomSound1 = sound1Item.Value?.ToString() ?? "";
				}
				SettingItem sound2Item = value.FirstOrDefault((SettingItem item) => item.Name == "HudVelocityAlertCustomSound2");
				if (sound2Item != null)
				{
					HudVelocityAlertCustomSound2 = sound2Item.Value?.ToString() ?? "";
				}
				SettingItem confluenceSoundItem = value.FirstOrDefault((SettingItem item) => item.Name == "ConfluenceAlertCustomSound");
				if (confluenceSoundItem != null)
				{
					ConfluenceAlertCustomSound = confluenceSoundItem.Value?.ToString() ?? "";
				}
				if (value.FirstOrDefault((SettingItem item) => item.Name == "CustomHudX")?.Value is int cx)
				{
					CustomHudX = cx;
					_customHudX = (cx >= 0) ? (float?)cx : null;
				}
				if (value.FirstOrDefault((SettingItem item) => item.Name == "CustomHudY")?.Value is int cy)
				{
					CustomHudY = cy;
					_customHudY = (cy >= 0) ? (float?)cy : null;
				}
				if (value.FirstOrDefault((SettingItem item) => item.Name == "FloatingHudX")?.Value is int fx)
				{
					FloatingHudX = fx;
				}
				if (value.FirstOrDefault((SettingItem item) => item.Name == "FloatingHudY")?.Value is int fy)
				{
					FloatingHudY = fy;
				}
				SyncFloatingHudState();
			}
		}

		public VelocityHubIndicator()
		{
			Name = "VelocityHubSG";
			Description = "Monitor de velocidad de cinta en tiempo real con alertas";
			// SPEC-019: garantizar OnUpdate(NewTick) para el respaldo de cinta.
			UpdateType = IndicatorUpdateType.OnTick;
			TapeDiagLog("ctor");
		}

		// SPEC-019: diagnóstico de cinta (contadores y log con límite de frecuencia).
		private static int s_instanceCounter;
		internal readonly int InstanceId = System.Threading.Interlocked.Increment(ref s_instanceCounter);
		private Symbol _lastKnownSymbol;
		private bool _diagPaintLogged;
		private long _diagNewLastCount;
		private long _diagFallbackCount;
		private long _diagOnUpdateTickCount;
		private long _diagOnUpdateCount;
		private DateTime _diagLastLogUtc = DateTime.MinValue;

		// Diagnóstico de cinta desactivado por defecto. Para activarlo: variable de entorno VELOCITYHUB_TAPE_DIAG=1 (y reiniciar Quantower).
		private static readonly bool s_tapeDiagEnabled = Environment.GetEnvironmentVariable("VELOCITYHUB_TAPE_DIAG") == "1";

		private void TapeDiagLog(string message)
		{
			if (!s_tapeDiagEnabled) return;
			try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "VelocityHub_Debug.log"), $"{DateTime.Now:HH:mm:ss.fff} [TAPE] i{InstanceId} {message}\n"); } catch { }
		}

		private int _diagQueueCount()
		{
			lock (_dataLock) { return _tapeTicksQueue.Count; }
		}

		private void TapeDiagPeriodic(Symbol active)
		{
			if (!s_tapeDiagEnabled) return;
			DateTime now = DateTime.UtcNow;
			if ((now - _diagLastLogUtc).TotalSeconds < 10.0)
			{
				return;
			}
			_diagLastLogUtc = now;
			long lastTick = System.Threading.Interlocked.Read(ref _lastTapeTickUtcTicks);
			string since = lastTick == 0 ? "never" : (now - new DateTime(lastTick, DateTimeKind.Utc)).TotalSeconds.ToString("0.0") + "s";
			Symbol hist = HistoricalData?.Symbol;
			TapeDiagLog($"sym={active?.Name} active#{active?.GetHashCode()} Symbol#{Symbol?.GetHashCode()} Hist#{hist?.GetHashCode()} hooked#{_subscribedSymbol?.GetHashCode()} newLast={System.Threading.Interlocked.Read(ref _diagNewLastCount)} onUpdate={System.Threading.Interlocked.Read(ref _diagOnUpdateCount)} onUpdateTick={System.Threading.Interlocked.Read(ref _diagOnUpdateTickCount)} fallback={System.Threading.Interlocked.Read(ref _diagFallbackCount)} sinceLastNewLast={since} queue={_diagQueueCount()} updateType={UpdateType}");
		}

		private long _lastTapeTickUtcTicks;
		private DateTime _lastTapeRehookUtc = DateTime.MinValue;
		private DateTime _fallbackBarTime = DateTime.MinValue;
		private double _fallbackBarVolume;
		private double _fallbackLastClose;

		private System.Reflection.PropertyInfo _chartInstrumentProp;
		private Type _chartInstrumentPropType;

		private Symbol GetChartInstrumentSymbol()
		{
			try
			{
				object chart = CurrentChart;
				if (chart == null) return null;
				Type type = chart.GetType();
				if (_chartInstrumentProp == null || _chartInstrumentPropType != type)
				{
					_chartInstrumentProp = type.GetProperty("Instrument", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
					_chartInstrumentPropType = type;
				}
				return _chartInstrumentProp?.GetValue(chart) as Symbol;
			}
			catch
			{
				return null;
			}
		}

		private Symbol GetActiveSymbol()
		{
			// SPEC-014: tras una reconexión de Quantower, Symbol/HistoricalData.Symbol pueden quedar como
			// instancias obsoletas que ya no emiten NewLast. El gráfico y el Core conservan la instancia viva.
			// SPEC-019: Quantower llama Dispose() y sigue usando la instancia; tras base.Dispose() Symbol/HistoricalData
			// pueden ser null. Se recuerda el último símbolo válido para poder re-enganchar la cinta.
			Symbol candidate = null;
			try { candidate = Symbol; } catch { }
			if (candidate == null) { try { candidate = HistoricalData?.Symbol; } catch { } }
			// Instrument del gráfico (símbolo vivo que sigue los cambios de instrumento aunque esta instancia esté "disposed").
			if (candidate == null) { candidate = GetChartInstrumentSymbol(); }
			if (candidate != null) { _lastKnownSymbol = candidate; }
			else { candidate = _lastKnownSymbol; }
			return candidate;
		}

		private void HookTape(Symbol symbol)
		{
			// SPEC-019: se engancha siempre a la instancia viva del gráfico (nunca a un símbolo de catálogo).
			if (_subscribedSymbol != null)
			{
				try { _subscribedSymbol.NewLast -= OnSymbolNewLast; } catch { }
				if (!string.Equals(_subscribedSymbol.Name, symbol.Name, StringComparison.OrdinalIgnoreCase))
				{
					// Cambio de instrumento: los ticks del anterior no deben mezclarse con el nuevo.
					lock (_dataLock)
					{
						_tapeTicksQueue.Clear();
					}
					_fallbackBarTime = DateTime.MinValue;
					_fallbackLastClose = 0.0;
					TapeDiagLog($"Symbol changed {_subscribedSymbol.Name} -> {symbol.Name}");
				}
			}
			_subscribedSymbol = symbol;
			try { _subscribedSymbol.NewLast -= OnSymbolNewLast; } catch { }
			_subscribedSymbol.NewLast += OnSymbolNewLast;
			_lastTapeRehookUtc = DateTime.UtcNow;
			_lastKnownSymbolName = symbol.Name ?? _lastKnownSymbolName;
			TapeDiagLog($"HookTape -> {symbol.Name} #{symbol.GetHashCode()}");
		}

		private void TryIngestFallbackTick(UpdateArgs args)
		{
			System.Threading.Interlocked.Increment(ref _diagOnUpdateCount);
			if (args.Reason == UpdateReason.NewTick)
			{
				System.Threading.Interlocked.Increment(ref _diagOnUpdateTickCount);
			}
			// SPEC-019: respaldo cuando Symbol.NewLast está mudo pero el gráfico sigue recibiendo ticks.
			if (args.Reason != UpdateReason.NewTick || Count == 0)
			{
				return;
			}
			long lastTick = System.Threading.Interlocked.Read(ref _lastTapeTickUtcTicks);
			if (lastTick != 0 && (DateTime.UtcNow - new DateTime(lastTick, DateTimeKind.Utc)).TotalSeconds < 3.0)
			{
				_fallbackBarTime = DateTime.MinValue;
				return;
			}
			double close = Close();
			double barVolume = Volume();
			DateTime barTime = Time();
			double size;
			if (_fallbackBarTime == barTime && barVolume >= _fallbackBarVolume)
			{
				size = barVolume - _fallbackBarVolume;
			}
			else
			{
				size = (_fallbackBarTime == DateTime.MinValue) ? 0.0 : barVolume;
			}
			double signedDelta = 0.0;
			if (_fallbackLastClose > 0.0)
			{
				signedDelta = (close > _fallbackLastClose) ? size : ((close < _fallbackLastClose) ? (0.0 - size) : 0.0);
			}
			_fallbackBarTime = barTime;
			_fallbackBarVolume = barVolume;
			_fallbackLastClose = close;
			if (size > 0.0)
			{
				System.Threading.Interlocked.Increment(ref _diagFallbackCount);
				lock (_dataLock)
				{
					_tapeTicksQueue.Enqueue(new Tuple<DateTime, double, double>(DateTime.UtcNow, size, signedDelta));
				}
			}
		}

		private void EnsureTapeHooked()
		{
			Symbol activeSymbol = GetActiveSymbol();
			if (activeSymbol == null)
			{
				if ((DateTime.UtcNow - _diagLastLogUtc).TotalSeconds >= 10.0)
				{
					_diagLastLogUtc = DateTime.UtcNow;
					TapeDiagLog("activeSymbol == null (Symbol/HistoricalData sin símbolo y sin símbolo recordado)");
				}
				return;
			}
			if (!string.IsNullOrEmpty(activeSymbol.Name))
			{
				_lastKnownSymbolName = activeSymbol.Name;
			}

			TapeDiagPeriodic(activeSymbol);
			DateTime now = DateTime.UtcNow;
			long lastTick = System.Threading.Interlocked.Read(ref _lastTapeTickUtcTicks);
			// SPEC-019: re-enganche inmediato si no hay enganche o cambió la instancia activa del gráfico.
			if (_subscribedSymbol == null || !ReferenceEquals(_subscribedSymbol, activeSymbol))
			{
				HookTape(activeSymbol);
				return;
			}

			// Watchdog: sin ticks en 15 s (reconexión / recarga), se re-engancha y se renueva la suscripción de Last.
			bool tapeStale = (now - (lastTick == 0 ? _lastTapeRehookUtc : new DateTime(lastTick, DateTimeKind.Utc))).TotalSeconds > 15.0
				&& (now - _lastTapeRehookUtc).TotalSeconds > 10.0;
			if (tapeStale)
			{
				HookTape(activeSymbol);
			}
		}

		private readonly object _healthLock = new object();

		private readonly object _hookLock = new object();
		private volatile string _healthStage = "idle";
		private long _healthEnterTicks;
		private DateTime _lastBusyLogUtc = DateTime.MinValue;
		private IChart _hookedChart;

		private void EnsureChartMouseHooked()
		{
			// SPEC-019: el enganche de ratón debe sobrevivir a cambios de timeframe / recargas (OnInit puede ver CurrentChart == null).
			IChart chart = CurrentChart;
			if (chart == null || ReferenceEquals(_hookedChart, chart))
			{
				return;
			}
			if (_hookedChart != null)
			{
				try
				{
					_hookedChart.MouseDown -= OnChartMouseDown;
					_hookedChart.MouseMove -= OnChartMouseMove;
					_hookedChart.MouseUp -= OnChartMouseUp;
				}
				catch { }
			}
			try
			{
				chart.MouseDown -= OnChartMouseDown;
				chart.MouseMove -= OnChartMouseMove;
				chart.MouseUp -= OnChartMouseUp;
				chart.MouseDown += OnChartMouseDown;
				chart.MouseMove += OnChartMouseMove;
				chart.MouseUp += OnChartMouseUp;
				_hookedChart = chart;
				TapeDiagLog("Mouse hooked");
			}
			catch (Exception ex)
			{
				TapeDiagLog("Mouse hook error: " + ex.Message);
			}
		}

		internal void EnsureIndicatorHealthy()
		{
			// SPEC-019: enganches ligeros (cinta y ratón) fuera del bloqueo pesado, para que nada los bloquee.
			if (System.Threading.Monitor.TryEnter(_hookLock))
			{
				try
				{
					EnsureChartMouseHooked();
					EnsureTapeHooked();
				}
				catch (Exception ex)
				{
					TapeDiagLog("Hook error: " + ex.Message);
				}
				finally
				{
					System.Threading.Monitor.Exit(_hookLock);
				}
			}

			// SPEC-013: serializar (se llama desde OnPaintChart, OnUpdate y el hilo flotante) y no propagar excepciones.
			if (!System.Threading.Monitor.TryEnter(_healthLock))
			{
				DateTime nowUtc = DateTime.UtcNow;
				long enter = System.Threading.Interlocked.Read(ref _healthEnterTicks);
				if (enter != 0 && (nowUtc - new DateTime(enter, DateTimeKind.Utc)).TotalSeconds > 5.0 && (nowUtc - _lastBusyLogUtc).TotalSeconds > 10.0)
				{
					_lastBusyLogUtc = nowUtc;
					TapeDiagLog($"HEALTH LOCK BUSY {(nowUtc - new DateTime(enter, DateTimeKind.Utc)).TotalSeconds:0}s at stage '{_healthStage}'");
				}
				return;
			}
			try
			{
				System.Threading.Interlocked.Exchange(ref _healthEnterTicks, DateTime.UtcNow.Ticks);
				EnsureIndicatorHealthyCore();
			}
			catch (Exception ex)
			{
				try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "VelocityHub_Debug.log"), $"{DateTime.Now}: EnsureIndicatorHealthy error: {ex.Message}\n"); } catch { }
			}
			finally
			{
				_healthStage = "idle";
				System.Threading.Interlocked.Exchange(ref _healthEnterTicks, 0L);
				System.Threading.Monitor.Exit(_healthLock);
			}
		}
		private void EnsureIndicatorHealthyCore()
		{
			// 1. (Cinta y ratón se enganchan en EnsureIndicatorHealthy, fuera de este bloqueo - SPEC-019)
			_healthStage = "floating-hud";

			// 2. Reactivar HUD flotante si está configurado y se cerró o dispuso
			if (CurrentChart != null && FloatingHud)
			{
				if (_floatingForm == null || _floatingForm.IsDisposed || FloatingHudForm.Current == null || FloatingHudForm.Current.IsDisposed)
				{
					StartFloatingHud();
				}
				else if (FloatingHudForm.Current != null && !FloatingHudForm.Current.IsDisposed)
				{
					FloatingHudForm.Current.SetIndicator(this);
				}
			}

			// 3. Reactivar motor y timer de opciones si está habilitado
			_healthStage = "options-rtd";
			if (ShowOptionsRow)
			{
				if (_optionsPollTimer == null)
				{
					try
					{
						EnsureRtdClient();
						_optionsPollTimer = new System.Timers.Timer(500.0);
						_optionsPollTimer.Elapsed += OnOptionsPollTimerElapsed;
						_optionsPollTimer.Start();
					}
					catch
					{
					}
				}
				else
				{
					EnsureRtdClient();
				}
			}
		}

		protected override void OnInit()
		{
			TapeDiagLog("OnInit");
			if (CustomHudX >= 0) _customHudX = CustomHudX;
			if (CustomHudY >= 0) _customHudY = CustomHudY;

			EnsureIndicatorHealthy();
		}

		protected override void OnUpdate(UpdateArgs args)
		{
			base.OnUpdate(args);
			EnsureIndicatorHealthy();
			TryIngestFallbackTick(args);
		}

		protected override void OnClear()
		{
			TapeDiagLog($"OnClear (queue had {_diagQueueCount()})");
			lock (_dataLock)
			{
				_tapeTicksQueue.Clear();
				foreach (AssetChain chain in _chains)
				{
					chain.Snapshots.Clear();
					chain.IsBaselineEstablished = false;
					chain.ChainSubscribedUtc = DateTime.MinValue;
				}
			}

			if (_subscribedSymbol != null)
			{
				try
				{
					_subscribedSymbol.NewLast -= OnSymbolNewLast;
				}
				catch
				{
				}
				_subscribedSymbol = null;
			}
			System.Threading.Interlocked.Exchange(ref _lastTapeTickUtcTicks, 0L);
			_fallbackBarTime = DateTime.MinValue;
			_fallbackLastClose = 0.0;

			base.OnClear();
			EnsureIndicatorHealthy();
		}

		public override void Dispose()
		{
			TapeDiagLog("Dispose");
			StopFloatingHud();
			FloatingHudForm.CloseAllFormsForIndicator(this);
			if (_hookedChart != null)
			{
				try
				{
					_hookedChart.MouseDown -= OnChartMouseDown;
					_hookedChart.MouseMove -= OnChartMouseMove;
					_hookedChart.MouseUp -= OnChartMouseUp;
				}
				catch { }
				_hookedChart = null;
			}
			if (_subscribedSymbol != null)
			{
				try
				{
					_subscribedSymbol.NewLast -= OnSymbolNewLast;
				}
				catch
				{
				}
				_subscribedSymbol = null;
			}
			if (Symbol != null)
			{
				try
				{
					Symbol.NewLast -= OnSymbolNewLast;
				}
				catch
				{
				}
			}
			lock (_dataLock)
			{
				_tapeTicksQueue.Clear();
				_chains.Clear();
			}
			if (_optionsPollTimer != null)
			{
				_optionsPollTimer.Stop();
				_optionsPollTimer.Dispose();
				_optionsPollTimer = null;
			}
			try
			{
				_rtdClient?.Dispose();
			}
			catch
			{
			}
			_rtdClient = null;
			base.Dispose();
		}

		// =========================================================================
		// MÉTODOS — Organizados según los 6 bloques de configuración
		// =========================================================================

		// -------------------------------------------------------------------------
		// Bloque 1: General y Modo del HUD (Sincronización e Hilo STA Flotante)
		// -------------------------------------------------------------------------
		public void SyncFloatingHudState()
		{
			if (CurrentChart == null)
				return;

			if (_floatingHud)
			{
				StartFloatingHud();
			}
			else
			{
				StopFloatingHud();
			}
		}

		private void StartFloatingHud()
		{
			if (CurrentChart == null || !FloatingHud)
				return;

			lock (s_FloatingHudGlobalLock)
			{
				if (FloatingHudForm.Current != null && !FloatingHudForm.Current.IsDisposed)
				{
					FloatingHudForm.Current.SetIndicator(this);
					_floatingForm = FloatingHudForm.Current;
					return;
				}

				if (_isStartingFloatingHud)
					return;

				_isStartingFloatingHud = true;

				try
				{
					_floatingHudThread = new Thread(() =>
					{
						ApplicationContext context = null;
						FloatingHudForm form = null;
						try
						{
							form = new FloatingHudForm(this);
							context = new ApplicationContext(form);
							lock (s_FloatingHudGlobalLock)
							{
								_floatingForm = form;
								_isStartingFloatingHud = false;
							}
							// SPEC-019: si el formulario fue dispuesto antes de arrancar el bucle, no ejecutar Run.
							if (!form.IsDisposed)
							{
								Application.Run(context);
							}
						}
						catch (Exception ex)
						{
							try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "VelocityHub_Debug.log"), $"{DateTime.Now}: Thread error: {ex}\n"); } catch { }
						}
						finally
						{
							lock (s_FloatingHudGlobalLock)
							{
								_isStartingFloatingHud = false;
								if (_floatingForm == form)
								{
									_floatingForm = null;
								}
							}
						}
					});
					_floatingHudThread.SetApartmentState(ApartmentState.STA);
					_floatingHudThread.IsBackground = true;
					_floatingHudThread.Start();
				}
				catch (Exception ex)
				{
					_isStartingFloatingHud = false;
					try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "VelocityHub_Debug.log"), $"{DateTime.Now}: StartFloatingHud error: {ex}\n"); } catch { }
				}
			}
		}

		private void StopFloatingHud()
		{
			lock (s_FloatingHudGlobalLock)
			{
				_isStartingFloatingHud = false;
				_isDraggingHud = false;

				if (_floatingForm != null)
				{
					var form = _floatingForm;
					_floatingForm = null;
					try
					{
						form.ForceClose();
					}
					catch
					{
					}
				}

				FloatingHudForm.CloseAllFormsForIndicator(this);
				_floatingHudThread = null;
			}
		}

		// -------------------------------------------------------------------------
		// Bloque 2: Flujo de Cinta - Fila 1 (Ingesta de Ticks y Formateo de Volumen)
		// -------------------------------------------------------------------------
		private void OnSymbolNewLast(Symbol symbol, Last last)
		{
			System.Threading.Interlocked.Exchange(ref _lastTapeTickUtcTicks, DateTime.UtcNow.Ticks);
			System.Threading.Interlocked.Increment(ref _diagNewLastCount);
			double signedDelta;
			if (last.AggressorFlag == AggressorFlag.Buy)
			{
				signedDelta = last.Size;
			}
			else
			{
				signedDelta = ((last.AggressorFlag == AggressorFlag.Sell) ? (0.0 - last.Size) : 0.0);
			}
			lock (_dataLock)
			{
				DateTime nowUtc = DateTime.UtcNow;
				_tapeTicksQueue.Enqueue(new Tuple<DateTime, double, double>(nowUtc, last.Size, signedDelta));
				// SPEC-019: acotar la cola aunque esta instancia no se esté pintando (gráfico oculto / instancia zombie).
				double maxWindowSeconds = GetTapeRetentionSeconds() + 5.0;
				DateTime ingestCutoff = nowUtc.AddSeconds(-maxWindowSeconds);
				while (_tapeTicksQueue.Count > 0 && _tapeTicksQueue.Peek().Item1 < ingestCutoff)
				{
					_tapeTicksQueue.Dequeue();
				}
			}
		}

		private string FormatVolumeNumber(double volume)
		{
			if (volume >= 1000.0)
			{
				return (volume / 1000.0).ToString("0.0") + "k";
			}
			if (volume <= -1000.0)
			{
				return (volume / 1000.0).ToString("0.0") + "k";
			}
			return volume.ToString("0");
		}

		// -------------------------------------------------------------------------
		// Bloque 3: Opciones 0DTE - Fila 2 (Muestreo RTD, Fórmulas y Celdas)
		// -------------------------------------------------------------------------
		private const float MatrixHeaderBaseHeight = 24f;
		private const float MatrixRowBaseHeight = 26f;

		// SPEC-024: vista inmutable de las 3 métricas de un activo para el HUD y el motor de alertas.
		private struct AssetMetricsView
		{
			public string Name;
			public bool HasChain;
			public bool HasAnyData;
			public float KineticRatio;
			public float DexRatio;
			public float VannaRatio;
			public bool KineticFlow;
			public bool DexFlow;
			public bool VannaFlow;
			public bool KineticSpike;
			public bool DexSpike;
			public bool VannaSpike;
		}

		// SPEC-024: activos configurados (slots 1..4), sin vacíos ni duplicados; SPX si todos están vacíos.
		internal List<string> GetConfiguredAssetNames()
		{
			List<string> names = new List<string>();
			string[] slots = new string[4] { GexUnderlying, GexUnderlying2, GexUnderlying3, GexUnderlying4 };
			foreach (string rawName in slots)
			{
				string name = (rawName ?? "").Trim();
				if (name.Length == 0)
				{
					continue;
				}
				bool isDuplicate = false;
				foreach (string existing in names)
				{
					if (string.Equals(existing, name, StringComparison.OrdinalIgnoreCase))
					{
						isDuplicate = true;
						break;
					}
				}
				if (!isDuplicate)
				{
					names.Add(name);
				}
			}
			if (names.Count == 0)
			{
				names.Add("SPX");
			}
			return names;
		}

		// SPEC-024: alto de la zona de datos (cinta + matriz) sin el pie; compartido por RenderHud y FloatingHudForm.
		internal float ComputeBaseHudHeight(float scale, int assetCount)
		{
			float tapeHeight = (float)HudHeight / 2f * scale;
			if (!ShowOptionsRow)
			{
				return tapeHeight;
			}
			return tapeHeight + (MatrixHeaderBaseHeight + MatrixRowBaseHeight * (float)assetCount) * scale;
		}

		internal int ComputeFloatingClientHeight()
		{
			float scale = (float)HudScale;
			return (int)Math.Ceiling(ComputeBaseHudHeight(scale, GetConfiguredAssetNames().Count) + 28f * scale);
		}

		private void EnsureRtdClient()
		{
			if (_rtdClient == null)
			{
				_rtdClient = new TosRtdClient();
				_rtdClient.Start();
				List<string> underlyings = new List<string>();
				lock (_dataLock)
				{
					foreach (AssetChain chain in _chains)
					{
						// Cliente nuevo: se debe reconstruir cada cadena desde cero.
						chain.IsChainSubscribed = false;
						chain.IsBaselineEstablished = false;
						chain.ChainSubscribedUtc = DateTime.MinValue;
						underlyings.Add(chain.RtdUnderlying);
					}
				}
				foreach (string underlying in underlyings)
				{
					SubscribeUnderlying(underlying);
				}
			}
			else if (!_rtdClient.IsConnected)
			{
				_rtdClient.Start();
			}
		}

		private void SubscribeUnderlying(string rtdUnderlying)
		{
			TosRtdClient rtd = _rtdClient;
			if (rtd == null || string.IsNullOrEmpty(rtdUnderlying))
			{
				return;
			}
			rtd.Subscribe("LAST", rtdUnderlying);
			rtd.Subscribe("MARK", rtdUnderlying);
			rtd.Subscribe("CLOSE", rtdUnderlying);
		}

		private void OnOptionsPollTimerElapsed(object sender, ElapsedEventArgs e)
		{
			// SPEC-013: en .NET moderno una excepción en Timer.Elapsed termina el proceso.
			try
			{
				OnOptionsPollTimerElapsedCore();
			}
			catch
			{
			}
		}

		// SPEC-024: reconcilia _chains con los slots de activos configurados (las llamadas RTD van fuera del lock).
		private void SyncChains()
		{
			List<string> desiredNames = GetConfiguredAssetNames();
			List<string> unsubscribePrefixes = new List<string>();
			List<string> newUnderlyings = new List<string>();
			lock (_dataLock)
			{
				for (int i = _chains.Count - 1; i >= 0; i--)
				{
					AssetChain existing = _chains[i];
					bool stillWanted = false;
					foreach (string desiredName in desiredNames)
					{
						if (string.Equals(desiredName, existing.Name, StringComparison.OrdinalIgnoreCase))
						{
							stillWanted = true;
							break;
						}
					}
					if (!stillWanted)
					{
						unsubscribePrefixes.Add(existing.Preset.GetOptionUnsubscribePrefix());
						_chains.RemoveAt(i);
					}
				}
				foreach (string desiredName in desiredNames)
				{
					if (FindChain(desiredName) != null)
					{
						continue;
					}
					InstrumentPreset preset = InstrumentPreset.GetByName(desiredName);
					if (preset == null)
					{
						continue;
					}
					AssetChain created = new AssetChain
					{
						Name = desiredName,
						Preset = preset,
						RtdUnderlying = preset.GetRtdUnderlying() ?? desiredName
					};
					_chains.Add(created);
					newUnderlyings.Add(created.RtdUnderlying);
				}
			}
			TosRtdClient rtd = _rtdClient;
			if (rtd != null)
			{
				foreach (string prefix in unsubscribePrefixes)
				{
					rtd.UnsubscribePrefix(prefix);
				}
			}
			foreach (string underlying in newUnderlyings)
			{
				SubscribeUnderlying(underlying);
			}
		}

		// Requiere lock (_dataLock) en el llamador.
		private AssetChain FindChain(string name)
		{
			foreach (AssetChain chain in _chains)
			{
				if (string.Equals(chain.Name, name, StringComparison.OrdinalIgnoreCase))
				{
					return chain;
				}
			}
			return null;
		}

		private static OptionsMetricSnapshot NearestSnapshot(IEnumerable<OptionsMetricSnapshot> snapshots, DateTime target)
		{
			OptionsMetricSnapshot best = null;
			double bestDistance = double.MaxValue;
			foreach (OptionsMetricSnapshot snapshot in snapshots)
			{
				double distance = Math.Abs((snapshot.TimestampUtc - target).TotalMilliseconds);
				if (distance < bestDistance)
				{
					bestDistance = distance;
					best = snapshot;
				}
			}
			return best;
		}

		private void OnOptionsPollTimerElapsedCore()
		{
			EnsureRtdClient();
			SyncChains();
			TosRtdClient rtd = _rtdClient;
			if (rtd == null || !rtd.IsConnected)
			{
				return;
			}
			List<AssetChain> chains;
			lock (_dataLock)
			{
				chains = new List<AssetChain>(_chains);
			}
			foreach (AssetChain chain in chains)
			{
				try
				{
					PollChain(chain);
				}
				catch
				{
				}
			}
			lock (_dataLock)
			{
				EvaluateAlertsFromTimer(DateTime.UtcNow);
			}
		}

		private void PollChain(AssetChain chain)
		{
			TosRtdClient rtd = _rtdClient;
			InstrumentPreset preset = chain.Preset;
			if (rtd == null || preset == null)
			{
				return;
			}
			string rtdUnderlying = chain.RtdUnderlying;
			double spotPrice = 0.0;
			double markPrice;
			double closePrice;
			if (rtd.Values.TryGetValue(rtdUnderlying + ":LAST", out var lastPrice) && lastPrice > 0.0)
			{
				spotPrice = lastPrice;
			}
			else if (rtd.Values.TryGetValue(rtdUnderlying + ":MARK", out markPrice) && markPrice > 0.0)
			{
				spotPrice = markPrice;
			}
			else if (rtd.Values.TryGetValue(rtdUnderlying + ":CLOSE", out closePrice) && closePrice > 0.0)
			{
				spotPrice = closePrice;
			}
			if (spotPrice <= 0.0)
			{
				return;
			}
			double candidateAtm = OptionSymbolBuilder.CalcATM(spotPrice, preset.StrikeInterval);
			if (chain.CurrentAtmStrike != 0.0 && Math.Abs(spotPrice - chain.CurrentAtmStrike) <= preset.StrikeInterval * 0.75)
			{
				candidateAtm = chain.CurrentAtmStrike;
			}
			if (!chain.IsChainSubscribed || (candidateAtm != chain.CurrentAtmStrike && Math.Abs(spotPrice - chain.CurrentAtmStrike) > preset.StrikeInterval * 0.65))
			{
				chain.CurrentAtmStrike = candidateAtm;
				DateTime expDate = OptionSymbolBuilder.Get0DteExpiration(OptionSymbolBuilder.GetEasternTime());
				chain.StrikePairs.Clear();
				for (int i = -15; i <= 15; i++)
				{
					double strike = chain.CurrentAtmStrike + (double)i * preset.StrikeInterval;
					string callSymbol = OptionSymbolBuilder.BuildSymbol(preset, expDate, strike, OptionType.Call);
					string putSymbol = OptionSymbolBuilder.BuildSymbol(preset, expDate, strike, OptionType.Put);
					chain.StrikePairs.Add((callSymbol, putSymbol));
					string[] quoteTypes = new string[5] { "VOLUME", "BID", "ASK", "LAST", "DELTA" };
					foreach (string quoteType in quoteTypes)
					{
						rtd.Subscribe(quoteType, callSymbol);
						rtd.Subscribe(quoteType, putSymbol);
					}
				}
				chain.IsChainSubscribed = true;
				chain.IsBaselineEstablished = false;
				chain.ChainSubscribedUtc = DateTime.UtcNow;
				lock (_dataLock)
				{
					chain.Snapshots.Clear();
				}
			}
			double kineticCallSum = 0.0;
			double kineticPutSum = 0.0;
			double dexCallSum = 0.0;
			double dexPutSum = 0.0;
			double vannaCallSum = 0.0;
			double vannaPutSum = 0.0;
			foreach (var (callSym, putSym) in chain.StrikePairs)
			{
				rtd.Values.TryGetValue(callSym + ":BID", out var callBid);
				rtd.Values.TryGetValue(callSym + ":ASK", out var callAsk);
				rtd.Values.TryGetValue(callSym + ":VOLUME", out var callVolume);
				rtd.Values.TryGetValue(callSym + ":DELTA", out var callDelta);
				rtd.Values.TryGetValue(putSym + ":BID", out var putBid);
				rtd.Values.TryGetValue(putSym + ":ASK", out var putAsk);
				rtd.Values.TryGetValue(putSym + ":VOLUME", out var putVolume);
				rtd.Values.TryGetValue(putSym + ":DELTA", out var putDelta);
				double callMid = (callBid + callAsk) / 2.0;
				double putMid = (putBid + putAsk) / 2.0;
				double contractMultiplier = preset.ContractMultiplier;
				double callHarmonic = ((callBid + callAsk != 0.0) ? (callBid * callAsk / (callBid + callAsk)) : callMid);
				double callWeightedVol = ((callHarmonic != 0.0) ? (callVolume * (callMid / callHarmonic)) : callVolume);
				kineticCallSum += ((callWeightedVol < 20000000.0 && callMid > 0.0) ? (callWeightedVol * contractMultiplier * callMid) : 0.0);
				double putHarmonic = ((putBid + putAsk != 0.0) ? (putBid * putAsk / (putBid + putAsk)) : putMid);
				double putWeightedVol = ((putHarmonic != 0.0) ? (putVolume * (putMid / putHarmonic)) : putVolume);
				kineticPutSum += ((putWeightedVol < 20000000.0 && putMid > 0.0) ? (putWeightedVol * contractMultiplier * putMid) : 0.0);
				dexCallSum += callVolume * Math.Abs(callDelta) * spotPrice * 0.01 * contractMultiplier;
				dexPutSum += putVolume * Math.Abs(putDelta) * spotPrice * 0.01 * contractMultiplier;
				double callVannaBase = callVolume * Math.Abs(callDelta) * 0.01;
				double putVannaBase = putVolume * Math.Abs(putDelta) * 0.01;
				vannaCallSum += callVannaBase * spotPrice * 0.01 * contractMultiplier;
				vannaPutSum += putVannaBase * spotPrice * 0.01 * contractMultiplier;
			}
			int populatedStrikes = 0;
			foreach (var (callSym, putSym) in chain.StrikePairs)
			{
				if (rtd.Values.ContainsKey(callSym + ":VOLUME") || rtd.Values.ContainsKey(callSym + ":BID") ||
					rtd.Values.ContainsKey(putSym + ":VOLUME") || rtd.Values.ContainsKey(putSym + ":BID"))
				{
					populatedStrikes++;
				}
			}

			bool isWarmupReady = (populatedStrikes >= (int)(chain.StrikePairs.Count * 0.70)) ||
				(chain.ChainSubscribedUtc != DateTime.MinValue && (DateTime.UtcNow - chain.ChainSubscribedUtc).TotalSeconds >= 3.0);

			if (!isWarmupReady)
			{
				return;
			}

			if (!chain.IsBaselineEstablished)
			{
				lock (_dataLock)
				{
					chain.Snapshots.Clear();
					OptionsMetricSnapshot baselineSnapshot = new OptionsMetricSnapshot
					{
						TimestampUtc = DateTime.UtcNow,
						KineticCall = kineticCallSum,
						KineticPut = kineticPutSum,
						DexCall = dexCallSum,
						DexPut = dexPutSum,
						VannaCall = vannaCallSum,
						VannaPut = vannaPutSum,
						KineticEma = 0.0,
						DexEma = 0.0,
						VannaEma = 0.0
					};
					chain.Snapshots.Enqueue(baselineSnapshot);
					chain.Latest = baselineSnapshot;
					chain.IsBaselineEstablished = true;
				}
				return;
			}
			lock (_dataLock)
			{
				DateTime utcNow = DateTime.UtcNow;
				DateTime kineticCutoff = utcNow.AddSeconds(-KineticIntervalSeconds);
				DateTime dexCutoff = utcNow.AddSeconds(-DexIntervalSeconds);
				DateTime vannaCutoff = utcNow.AddSeconds(-VannaIntervalSeconds);

				OptionsMetricSnapshot kineticRef = NearestSnapshot(chain.Snapshots, kineticCutoff);
				OptionsMetricSnapshot dexRef = NearestSnapshot(chain.Snapshots, dexCutoff);
				OptionsMetricSnapshot vannaRef = NearestSnapshot(chain.Snapshots, vannaCutoff);

				double currentKinetic = kineticCallSum + kineticPutSum;
				double currentDex = dexCallSum + dexPutSum;
				double currentVanna = vannaCallSum + vannaPutSum;

				double kineticTotal = (kineticRef != null) ? Math.Max(0.0, currentKinetic - (kineticRef.KineticCall + kineticRef.KineticPut)) : 0.0;
				double dexTotal = (dexRef != null) ? Math.Max(0.0, currentDex - (dexRef.DexCall + dexRef.DexPut)) : 0.0;
				double vannaTotal = (vannaRef != null) ? Math.Max(0.0, currentVanna - (vannaRef.VannaCall + vannaRef.VannaPut)) : 0.0;

				OptionsMetricSnapshot currentSnapshot = new OptionsMetricSnapshot
				{
					TimestampUtc = utcNow,
					KineticCall = kineticCallSum,
					KineticPut = kineticPutSum,
					DexCall = dexCallSum,
					DexPut = dexPutSum,
					VannaCall = vannaCallSum,
					VannaPut = vannaPutSum
				};
				OptionsMetricSnapshot previousSnapshot = ((chain.Snapshots.Count > 0) ? chain.Snapshots.Last() : null);
				if (previousSnapshot != null)
				{
					currentSnapshot.KineticEma = 0.1 * kineticTotal + 0.9 * previousSnapshot.KineticEma;
					currentSnapshot.DexEma = 0.1 * dexTotal + 0.9 * previousSnapshot.DexEma;
					currentSnapshot.VannaEma = 0.1 * vannaTotal + 0.9 * previousSnapshot.VannaEma;
				}
				else
				{
					currentSnapshot.KineticEma = kineticTotal;
					currentSnapshot.DexEma = dexTotal;
					currentSnapshot.VannaEma = vannaTotal;
				}
				chain.Snapshots.Enqueue(currentSnapshot);
				chain.Latest = currentSnapshot;
			}
		}

		// SPEC-024: requiere lock (_dataLock) en el llamador. Purga la cola de la cadena y calcula ratios por métrica.
		private AssetMetricsView ComputeAssetMetrics(AssetChain chain, DateTime utcNow)
		{
			DateTime kineticCutoff = utcNow.AddSeconds(-KineticIntervalSeconds);
			DateTime dexCutoff = utcNow.AddSeconds(-DexIntervalSeconds);
			DateTime vannaCutoff = utcNow.AddSeconds(-VannaIntervalSeconds);
			DateTime oldestOptionCutoff = kineticCutoff;
			if (dexCutoff < oldestOptionCutoff)
			{
				oldestOptionCutoff = dexCutoff;
			}
			if (vannaCutoff < oldestOptionCutoff)
			{
				oldestOptionCutoff = vannaCutoff;
			}
			while (chain.Snapshots.Count > 0 && chain.Snapshots.Peek().TimestampUtc < oldestOptionCutoff)
			{
				chain.Snapshots.Dequeue();
			}
			double kineticCallDelta = 0.0;
			double kineticPutDelta = 0.0;
			double dexCallDelta = 0.0;
			double dexPutDelta = 0.0;
			double vannaCallDelta = 0.0;
			double vannaPutDelta = 0.0;
			OptionsMetricSnapshot latestSnapshot = ((chain.Snapshots.Count > 0) ? chain.Snapshots.Last() : null);
			if (latestSnapshot != null && chain.IsBaselineEstablished)
			{
				OptionsMetricSnapshot kineticRef = NearestSnapshot(chain.Snapshots, kineticCutoff);
				OptionsMetricSnapshot dexRef = NearestSnapshot(chain.Snapshots, dexCutoff);
				OptionsMetricSnapshot vannaRef = NearestSnapshot(chain.Snapshots, vannaCutoff);
				if (kineticRef != null)
				{
					kineticCallDelta = Math.Max(0.0, latestSnapshot.KineticCall - kineticRef.KineticCall);
					kineticPutDelta = Math.Max(0.0, latestSnapshot.KineticPut - kineticRef.KineticPut);
				}
				if (dexRef != null)
				{
					dexCallDelta = Math.Max(0.0, latestSnapshot.DexCall - dexRef.DexCall);
					dexPutDelta = Math.Max(0.0, latestSnapshot.DexPut - dexRef.DexPut);
				}
				if (vannaRef != null)
				{
					vannaCallDelta = Math.Max(0.0, latestSnapshot.VannaCall - vannaRef.VannaCall);
					vannaPutDelta = Math.Max(0.0, latestSnapshot.VannaPut - vannaRef.VannaPut);
				}
			}
			OptionsMetricSnapshot latest = chain.Latest;
			bool hasKineticData = latest.KineticCall != 0.0 || latest.KineticPut != 0.0;
			bool hasDexData = latest.DexCall != 0.0 || latest.DexPut != 0.0;
			bool hasVannaData = latest.VannaCall != 0.0 || latest.VannaPut != 0.0;
			(string, Color, float) kineticCell = FormatOptionMetricCell(kineticCallDelta, kineticPutDelta, hasKineticData, latest.KineticEma);
			(string, Color, float) dexCell = FormatOptionMetricCell(dexCallDelta, dexPutDelta, hasDexData, latest.DexEma);
			(string, Color, float) vannaCell = FormatOptionMetricCell(vannaCallDelta, vannaPutDelta, hasVannaData, latest.VannaEma);
			return new AssetMetricsView
			{
				Name = chain.Name,
				HasChain = true,
				HasAnyData = hasKineticData || hasDexData || hasVannaData,
				KineticRatio = kineticCell.Item3,
				DexRatio = dexCell.Item3,
				VannaRatio = vannaCell.Item3,
				KineticFlow = (kineticCallDelta + kineticPutDelta) > 0.0,
				DexFlow = (dexCallDelta + dexPutDelta) > 0.0,
				VannaFlow = (vannaCallDelta + vannaPutDelta) > 0.0,
				KineticSpike = kineticCell.Item1.EndsWith("⚡", StringComparison.Ordinal),
				DexSpike = dexCell.Item1.EndsWith("⚡", StringComparison.Ordinal),
				VannaSpike = vannaCell.Item1.EndsWith("⚡", StringComparison.Ordinal)
			};
		}

		// SPEC-024: % de confluencia general = participación media del bando dominante entre todas las métricas con flujo.
		private float ComputeGeneralConfluence(List<AssetMetricsView> views, out bool isCalls, out bool hasData)
		{
			List<float> ratios = new List<float>();
			foreach (AssetMetricsView view in views)
			{
				if (view.KineticFlow)
				{
					ratios.Add(view.KineticRatio);
				}
				if (view.DexFlow)
				{
					ratios.Add(view.DexRatio);
				}
				if (view.VannaFlow)
				{
					ratios.Add(view.VannaRatio);
				}
			}
			if (ratios.Count == 0)
			{
				isCalls = true;
				hasData = false;
				return 0f;
			}
			float average = ratios.Average();
			isCalls = average >= 0.5f;
			hasData = true;
			return isCalls ? average : (1f - average);
		}

		private (string text, Color color, float callRatio) FormatOptionMetricCell(double callFlow, double putFlow, bool hasData, double emaBaseline)
		{
			double totalFlow = callFlow + putFlow;
			if (totalFlow <= 0.0)
			{
				if (hasData)
				{
					return (text: "FLAT", color: Color.DarkGray, callRatio: 0.5f);
				}
				return (text: "NO VOL", color: Color.DarkOrange, callRatio: 0.5f);
			}
			bool isSpike = emaBaseline > 0.0 && totalFlow > emaBaseline * 1.15;
			string spikeSuffix = (isSpike ? " ⚡" : "");
			string formattedText = FormatDollarFlow(totalFlow) + spikeSuffix;
			float callRatio = (float)(callFlow / totalFlow);
			if (!(callRatio >= 0.5f))
			{
				return (text: formattedText, color: isSpike ? Color.FromArgb(255, 255, 80, 80) : BidColor, callRatio: callRatio);
			}
			return (text: formattedText, color: isSpike ? Color.FromArgb(255, 0, 220, 100) : AskColor, callRatio: callRatio);
		}

		internal static string FormatDollarFlow(double dollarAmount)
		{
			if (!(dollarAmount >= 1000000.0))
			{
				if (!(dollarAmount >= 1000.0))
				{
					return $"${dollarAmount:F0}";
				}
				return $"${dollarAmount / 1000.0:F0}K";
			}
			return $"${dollarAmount / 1000000.0:F1}M";
		}

		// -------------------------------------------------------------------------
		// Bloque 4: Alertas y Sonido (Reproducción Asíncrona WAV en ThreadPool con Fallback)
		// -------------------------------------------------------------------------
		private static string ResolveDefaultAlertSound()
		{
			if (s_quantowerDefaultAlertResolved)
			{
				return s_quantowerDefaultAlertPath;
			}
			try
			{
				string candidate1 = @"C:\AMP Quantower\TradingPlatform\v1.146.7\bin\Sounds\DefaultAlert.wav";
				if (File.Exists(candidate1))
				{
					s_quantowerDefaultAlertPath = candidate1;
					s_quantowerDefaultAlertResolved = true;
					return s_quantowerDefaultAlertPath;
				}
				string baseDir = AppDomain.CurrentDomain.BaseDirectory;
				if (!string.IsNullOrEmpty(baseDir))
				{
					string candidate2 = Path.Combine(baseDir, "Sounds", "DefaultAlert.wav");
					if (File.Exists(candidate2))
					{
						s_quantowerDefaultAlertPath = candidate2;
						s_quantowerDefaultAlertResolved = true;
						return s_quantowerDefaultAlertPath;
					}
				}
			}
			catch
			{
			}
			s_quantowerDefaultAlertResolved = true;
			return null;
		}

		private void PlayAlertSoundAsync(string soundFilePath, string alertMessage = null)
		{
			if (!string.IsNullOrEmpty(alertMessage))
			{
				try
				{
					Core.Instance.Loggers.Log($"[VelocityHub] {alertMessage}");
				}
				catch
				{
				}
			}

			ThreadPool.QueueUserWorkItem(delegate
			{
				try
				{
					if (!string.IsNullOrEmpty(soundFilePath) && File.Exists(soundFilePath))
					{
						using SoundPlayer soundPlayer = new SoundPlayer(soundFilePath);
						soundPlayer.PlaySync();
						return;
					}

					string defaultWav = ResolveDefaultAlertSound();
					if (!string.IsNullOrEmpty(defaultWav) && File.Exists(defaultWav))
					{
						using SoundPlayer soundPlayer = new SoundPlayer(defaultWav);
						soundPlayer.PlaySync();
						return;
					}

					SystemSounds.Asterisk.Play();
				}
				catch
				{
					try
					{
						SystemSounds.Beep.Play();
					}
					catch
					{
					}
				}
			});
		}

		private (bool isBullish, bool isBearish) EvaluateOptionsConfluenceWithHysteresis(IReadOnlyList<float> ratios, bool hasOptionsData)
		{
			if (!hasOptionsData || ratios == null || ratios.Count == 0)
			{
				_isBullishConfluenceRetained = false;
				_isBearishConfluenceRetained = false;
				return (false, false);
			}

			float entryBullish = (float)ConfluenceThreshold / 100f;
			float exitBullish = (float)Math.Min(ConfluenceRetentionThreshold, ConfluenceThreshold - 5) / 100f;
			float entryBearish = 1f - entryBullish;
			float exitBearish = 1f - exitBullish;

			bool meetsBullishEntry = ratios.All(ratio => ratio >= entryBullish);
			bool meetsBullishRetention = ratios.All(ratio => ratio >= exitBullish);

			if (_isBullishConfluenceRetained)
			{
				_isBullishConfluenceRetained = meetsBullishRetention;
			}
			else
			{
				_isBullishConfluenceRetained = meetsBullishEntry;
			}

			bool meetsBearishEntry = ratios.All(ratio => ratio <= entryBearish);
			bool meetsBearishRetention = ratios.All(ratio => ratio <= exitBearish);

			if (_isBearishConfluenceRetained)
			{
				_isBearishConfluenceRetained = meetsBearishRetention;
			}
			else
			{
				_isBearishConfluenceRetained = meetsBearishEntry;
			}

			if (_isBullishConfluenceRetained && _isBearishConfluenceRetained)
			{
				_isBearishConfluenceRetained = false;
			}

			return (_isBullishConfluenceRetained, _isBearishConfluenceRetained);
		}

		private void CheckAlerts(double vol1Sum, double vol2Sum, double deltaSum, IReadOnlyList<float> ratios, bool hasOptionsData, DateTime utcNow)
		{
			int cooldown = Math.Max(1, AlertCooldownSeconds);

			// Alerta V1
			if (EnableHudVelocityAlert1)
			{
				bool thresholdReached = vol1Sum >= (double)HudVelocityAlertThreshold1;
				if (thresholdReached)
				{
					if (_vel1Armed || (utcNow - _lastVel1AlertUtc).TotalSeconds >= cooldown)
					{
						_lastVel1AlertUtc = utcNow;
						_vel1Armed = false;
						PlayAlertSoundAsync(HudVelocityAlertCustomSound1, $"🔔 ALERTA V1: Volumen {vol1Sum:N0} >= {HudVelocityAlertThreshold1:N0} contratos");
					}
				}
				else if (vol1Sum < (double)HudVelocityAlertThreshold1 * 0.85)
				{
					_vel1Armed = true;
				}
			}
			else
			{
				_vel1Armed = true;
			}

			// Alerta V2
			if (EnableHudVelocityAlert2)
			{
				bool thresholdReached = vol2Sum >= (double)HudVelocityAlertThreshold2;
				if (thresholdReached)
				{
					if (_vel2Armed || (utcNow - _lastVel2AlertUtc).TotalSeconds >= cooldown)
					{
						_lastVel2AlertUtc = utcNow;
						_vel2Armed = false;
						PlayAlertSoundAsync(HudVelocityAlertCustomSound2, $"🔔 ALERTA V2: Volumen {vol2Sum:N0} >= {HudVelocityAlertThreshold2:N0} contratos");
					}
				}
				else if (vol2Sum < (double)HudVelocityAlertThreshold2 * 0.85)
				{
					_vel2Armed = true;
				}
			}
			else
			{
				_vel2Armed = true;
			}

			// Alerta Confluencia
			if (EnableConfluenceAlert && hasOptionsData)
			{
				(bool isBullishOptions, bool isBearishOptions) = EvaluateOptionsConfluenceWithHysteresis(ratios, hasOptionsData);

				bool isBullishSignal = isBullishOptions && deltaSum >= (double)ConfluenceMinDelta;
				bool isBearishSignal = isBearishOptions && deltaSum <= (double)(-ConfluenceMinDelta);
				bool volumeOk = !ConfluenceRequiresVolume || vol1Sum >= (double)HudVelocityAlertThreshold1;

				if ((isBullishSignal || isBearishSignal) && volumeOk)
				{
					if (_confluenceArmed || (utcNow - _lastConfluenceAlertUtc).TotalSeconds >= cooldown)
					{
						_lastConfluenceAlertUtc = utcNow;
						_confluenceArmed = false;
						string dir = isBullishSignal ? "ALCISTA (CALLS)" : "BAJISTA (PUTS)";
						PlayAlertSoundAsync(ConfluenceAlertCustomSound, $"⚡ CONFLUENCIA {dir}: Delta {deltaSum:+#,##0;-#,##0;0} | Vol1 {vol1Sum:N0}");
					}
				}
				else
				{
					_confluenceArmed = true;
				}
			}
			else
			{
				_confluenceArmed = true;
			}
		}

		// SPEC-020: periodo de retención de la cola de cinta = la ventana más larga mostrada o evaluada.
		private double GetTapeRetentionSeconds()
		{
			return Math.Max(
				Math.Max((double)HudVelocityInterval, (double)HudVelocityInterval2),
				(double)HudDeltaInterval);
		}

		private void EvaluateAlertsFromTimer(DateTime utcNow)
		{
			if (!EnableHudVelocityAlert1 && !EnableHudVelocityAlert2 && !EnableConfluenceAlert)
			{
				return;
			}

			// SPEC-020: no recortar por debajo de la ventana más larga, o RenderHud pierde datos.
			DateTime oldestTapeCutoff = utcNow.AddSeconds(-GetTapeRetentionSeconds());
			while (_tapeTicksQueue.Count > 0 && _tapeTicksQueue.Peek().Item1 < oldestTapeCutoff)
			{
				_tapeTicksQueue.Dequeue();
			}

			double vol1Sum = 0.0;
			double vol2Sum = 0.0;
			double deltaSum = 0.0;
			DateTime vel1Cutoff = utcNow.AddSeconds(-HudVelocityInterval);
			DateTime vel2Cutoff = utcNow.AddSeconds(-HudVelocityInterval2);
			DateTime deltaCutoffVal = utcNow.AddSeconds(-HudDeltaInterval);

			foreach (var tick in _tapeTicksQueue)
			{
				if (tick.Item1 >= vel1Cutoff)
				{
					vol1Sum += tick.Item2;
				}
				if (tick.Item1 >= vel2Cutoff)
				{
					vol2Sum += tick.Item2;
				}
				if (tick.Item1 >= deltaCutoffVal)
				{
					deltaSum += tick.Item3;
				}
			}

			// SPEC-024: la confluencia exige alineación de las 3 métricas de cada activo con datos.
			List<float> confluenceRatios = new List<float>();
			bool hasOptionsData = false;
			foreach (AssetChain chain in _chains)
			{
				if (!chain.IsBaselineEstablished)
				{
					continue;
				}
				AssetMetricsView view = ComputeAssetMetrics(chain, utcNow);
				if (!view.HasAnyData)
				{
					continue;
				}
				hasOptionsData = true;
				confluenceRatios.Add(view.KineticRatio);
				confluenceRatios.Add(view.DexRatio);
				confluenceRatios.Add(view.VannaRatio);
			}

			CheckAlerts(vol1Sum, vol2Sum, deltaSum, confluenceRatios, hasOptionsData, utcNow);
		}

		// -------------------------------------------------------------------------
		// Bloque 5: Tamaño y Posición del HUD (Geometría e Interacción de Ratón)
		// -------------------------------------------------------------------------
		internal GraphicsPath CreateRoundedRectPath(RectangleF bounds, int cornerRadius)
		{
			GraphicsPath graphicsPath = new GraphicsPath();
			if (cornerRadius <= 0)
			{
				graphicsPath.AddRectangle(bounds);
				return graphicsPath;
			}
			float diameter = (float)cornerRadius * 2f;
			graphicsPath.AddArc(bounds.X, bounds.Y, diameter, diameter, 180f, 90f);
			graphicsPath.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270f, 90f);
			graphicsPath.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0f, 90f);
			graphicsPath.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90f, 90f);
			graphicsPath.CloseFigure();
			return graphicsPath;
		}

		private void OnChartMouseDown(object sender, ChartMouseNativeEventArgs e)
		{
			if (FloatingHud)
				return;

			if (_hudBounds.Contains(e.Location))
			{
				if (e.Button == NativeMouseButtons.Right || e.Button == NativeMouseButtons.Middle)
				{
					ResetHudPosition(e);
					return;
				}

				if (e.Button == NativeMouseButtons.Left)
				{
					DateTime now = DateTime.UtcNow;
					double elapsedMs = (now - _lastHudClickTime).TotalMilliseconds;
					bool isDblClick = (e.Clicks >= 2) || (elapsedMs > 20.0 && elapsedMs < 500.0 &&
						Math.Abs(e.X - _lastHudClickPos.X) < 15f && Math.Abs(e.Y - _lastHudClickPos.Y) < 15f);

					if (isDblClick)
					{
						ResetHudPosition(e);
						return;
					}

					_lastHudClickTime = now;
					_lastHudClickPos = new PointF(e.X, e.Y);
					_dragStartPos = new PointF(e.X, e.Y);
					_hasMovedDragging = false;
					_isDraggingHud = true;
					_dragOffset = new PointF(e.X - _hudBounds.X, e.Y - _hudBounds.Y);
					e.NeedMouseCapture = true;
					e.Handled = true;
					e.NeedRedraw = true;
				}
			}
		}

		private void ResetHudPosition(ChartMouseNativeEventArgs e)
		{
			_isDraggingHud = false;
			_hasMovedDragging = false;
			_lastHudClickTime = DateTime.MinValue;
			_customHudX = null;
			_customHudY = null;
			CustomHudX = -1;
			CustomHudY = -1;
			e.NeedMouseCapture = false;
			e.Handled = true;
			e.NeedRedraw = true;
		}

		private void OnChartMouseMove(object sender, ChartMouseNativeEventArgs e)
		{
			if (_isDraggingHud)
			{
				float dx = Math.Abs(e.X - _dragStartPos.X);
				float dy = Math.Abs(e.Y - _dragStartPos.Y);
				if (dx > 3f || dy > 3f)
				{
					_hasMovedDragging = true;
				}

				if (_hasMovedDragging)
				{
					Rectangle bounds = (e.Window != null && !e.Window.ClientRectangle.IsEmpty)
						? e.Window.ClientRectangle
						: (CurrentChart != null && CurrentChart.MainWindow != null ? CurrentChart.MainWindow.ClientRectangle : Rectangle.Empty);

					float newX = e.X - _dragOffset.X;
					float newY = e.Y - _dragOffset.Y;

					if (!bounds.IsEmpty)
					{
						newX = Math.Max(bounds.Left, Math.Min(newX, bounds.Right - _hudBounds.Width));
						newY = Math.Max(bounds.Top, Math.Min(newY, bounds.Bottom - _hudBounds.Height));
					}

					_customHudX = newX;
					_customHudY = newY;

					e.Handled = true;
					e.NeedRedraw = true;
				}
			}
		}

		private void OnChartMouseUp(object sender, ChartMouseNativeEventArgs e)
		{
			if (_isDraggingHud)
			{
				_isDraggingHud = false;
				e.NeedMouseCapture = false;
				if (_hasMovedDragging && _customHudX.HasValue && _customHudY.HasValue)
				{
					CustomHudX = (int)_customHudX.Value;
					CustomHudY = (int)_customHudY.Value;
				}
				e.Handled = true;
				e.NeedRedraw = true;
			}
		}

		// -------------------------------------------------------------------------
		// Bloque 6: Colores, Tema Visual y Motor de Renderizado GDI+ del HUD
		// -------------------------------------------------------------------------
		public override void OnPaintChart(PaintChartEventArgs args)
		{
			base.OnPaintChart(args);
			if (!_diagPaintLogged) { _diagPaintLogged = true; TapeDiagLog("first OnPaintChart"); }
			EnsureIndicatorHealthy();
			if (!FloatingHud)
			{
				Graphics graphics = args.Graphics;
				graphics.SmoothingMode = SmoothingMode.AntiAlias;
				RenderHud(graphics, args.Rectangle);
			}
		}

		public void PaintHudFloating(Graphics g, Rectangle bounds)
		{
			RenderHud(g, bounds, isFloating: true);
		}

		private void DrawAutoFitText(Graphics g, string text, Font baseFont, Brush brush, float x, float y, float maxWidth, float scale)
		{
			float fontSize = baseFont.Size;
			Font font = new Font(baseFont.FontFamily, fontSize, baseFont.Style);
			SizeF measuredSize = g.MeasureString(text, font);
			while (measuredSize.Width > maxWidth && fontSize > 8f * scale)
			{
				fontSize -= 1f * scale;
				font.Dispose();
				font = new Font(baseFont.FontFamily, fontSize, baseFont.Style);
				measuredSize = g.MeasureString(text, font);
			}
			float verticalOffset = (g.MeasureString("0", baseFont).Height - measuredSize.Height) / 2f;
			if (verticalOffset < 0f)
			{
				verticalOffset = 0f;
			}
			g.DrawString(text, font, brush, x, y + verticalOffset);
			font.Dispose();
		}

		private void RenderHud(Graphics g, Rectangle chartBounds, bool isFloating = false)
		{
			double vol1Sum = 0.0;
			double deltaSum = 0.0;
			double vol2Sum = 0.0;
			DateTime utcNow = DateTime.UtcNow;
			DateTime vel1Cutoff = utcNow.AddSeconds(-HudVelocityInterval);
			DateTime deltaCutoff = utcNow.AddSeconds(-HudDeltaInterval);
			DateTime vel2Cutoff = utcNow.AddSeconds(-HudVelocityInterval2);
			DateTime oldestTickCutoff = vel1Cutoff;
			if (deltaCutoff < oldestTickCutoff)
			{
				oldestTickCutoff = deltaCutoff;
			}
			if (vel2Cutoff < oldestTickCutoff)
			{
				oldestTickCutoff = vel2Cutoff;
			}
			List<string> assetNames = ShowOptionsRow ? GetConfiguredAssetNames() : new List<string>();
			List<AssetMetricsView> views = new List<AssetMetricsView>();
			bool anyBaselineEstablished = false;
			lock (_dataLock)
			{
				while (_tapeTicksQueue.Count > 0 && _tapeTicksQueue.Peek().Item1 < oldestTickCutoff)
				{
					_tapeTicksQueue.Dequeue();
				}
				foreach (Tuple<DateTime, double, double> tick in _tapeTicksQueue)
				{
					if (tick.Item1 >= vel1Cutoff)
					{
						vol1Sum += tick.Item2;
					}
					if (tick.Item1 >= deltaCutoff)
					{
						deltaSum += tick.Item3;
					}
					if (tick.Item1 >= vel2Cutoff)
					{
						vol2Sum += tick.Item2;
					}
				}
				foreach (string assetName in assetNames)
				{
					AssetChain assetChain = FindChain(assetName);
					views.Add((assetChain != null) ? ComputeAssetMetrics(assetChain, utcNow) : new AssetMetricsView { Name = assetName });
				}
				foreach (AssetChain assetChain in _chains)
				{
					if (assetChain.IsBaselineEstablished)
					{
						anyBaselineEstablished = true;
					}
				}
			}

			// SPEC-024: ratios de las 3 métricas de cada activo con datos alimentan la confluencia y las alertas.
			List<float> confluenceRatios = new List<float>();
			bool hasOptionsData = false;
			foreach (AssetMetricsView view in views)
			{
				if (!view.HasAnyData)
				{
					continue;
				}
				hasOptionsData = true;
				confluenceRatios.Add(view.KineticRatio);
				confluenceRatios.Add(view.DexRatio);
				confluenceRatios.Add(view.VannaRatio);
			}
			(bool isBullishOptionsConfluence, bool isBearishOptionsConfluence) = EvaluateOptionsConfluenceWithHysteresis(confluenceRatios, hasOptionsData);
			CheckAlerts(vol1Sum, vol2Sum, deltaSum, confluenceRatios, hasOptionsData, utcNow);
			float generalConfluence = ComputeGeneralConfluence(views, out bool generalIsCalls, out bool hasGeneralConfluence);

			float scale = (float)HudScale;
			float hudWidth = (float)HudWidth * scale;
			float tapeHeight = (float)HudHeight / 2f * scale;
			float matrixHeaderHeight = ShowOptionsRow ? (MatrixHeaderBaseHeight * scale) : 0f;
			float matrixRowHeight = MatrixRowBaseHeight * scale;
			float baseHudHeight = ComputeBaseHudHeight(scale, assetNames.Count);
			float footerHeight = 28f * scale;
			float hudHeight = baseHudHeight + footerHeight;
			float rowHeight = tapeHeight;
			float hudX;
			float hudY;
			if (isFloating)
			{
				hudX = 0f;
				hudY = 0f;
			}
			else if (_customHudX.HasValue && _customHudY.HasValue)
			{
				hudX = Math.Max(chartBounds.Left, Math.Min(_customHudX.Value, (float)chartBounds.Right - hudWidth));
				hudY = Math.Max(chartBounds.Top, Math.Min(_customHudY.Value, (float)chartBounds.Bottom - hudHeight));
			}
			else
			{
				float autoX = (float)(chartBounds.Right - HudMarginX) - hudWidth;
				float autoY = (float)(chartBounds.Bottom - HudMarginY) - hudHeight;
				hudX = Math.Max(chartBounds.Left, Math.Min(autoX, (float)chartBounds.Right - hudWidth));
				hudY = Math.Max(chartBounds.Top, Math.Min(autoY, (float)chartBounds.Bottom - hudHeight));
			}
			if (!isFloating)
			{
				_hudBounds = new RectangleF(hudX, hudY, hudWidth, hudHeight);
			}
			RectangleF hudRect = new RectangleF(hudX, hudY, hudWidth, hudHeight);
			Color deltaDirectionColor;
			if (deltaSum > 0.0)
			{
				deltaDirectionColor = AskColor;
			}
			else
			{
				deltaDirectionColor = ((deltaSum < 0.0) ? BidColor : Color.Gray);
			}
			int alpha = (int)(255f * ((float)HudOpacity / 100f));
			Color backgroundColor = HudBgColor;
			if (EnableDynamicBackground)
			{
				if (isBullishOptionsConfluence && deltaSum > 0.0)
				{
					backgroundColor = Color.FromArgb((int)((float)(int)HudBgColor.R * 0.4f + (float)(int)AskColor.R * 0.6f), (int)((float)(int)HudBgColor.G * 0.4f + (float)(int)AskColor.G * 0.6f), (int)((float)(int)HudBgColor.B * 0.4f + (float)(int)AskColor.B * 0.6f));
				}
				else if (isBearishOptionsConfluence && deltaSum < 0.0)
				{
					backgroundColor = Color.FromArgb((int)((float)(int)HudBgColor.R * 0.4f + (float)(int)BidColor.R * 0.6f), (int)((float)(int)HudBgColor.G * 0.4f + (float)(int)BidColor.G * 0.6f), (int)((float)(int)HudBgColor.B * 0.4f + (float)(int)BidColor.B * 0.6f));
				}
			}
			using (GraphicsPath path = CreateRoundedRectPath(hudRect, (int)(8f * scale)))
			{
				using (SolidBrush bgBrush = new SolidBrush(Color.FromArgb(alpha, backgroundColor.R, backgroundColor.G, backgroundColor.B)))
				{
					g.FillPath(bgBrush, path);
				}
				using (LinearGradientBrush gradientBrush = new LinearGradientBrush(hudRect, Color.FromArgb((int)(30f * ((float)HudOpacity / 100f)), deltaDirectionColor), Color.Transparent, LinearGradientMode.Vertical))
				{
					g.FillPath(gradientBrush, path);
				}
				Color borderColor = _isDraggingHud
					? Color.FromArgb(220, 160, 165, 175)
					: Color.FromArgb(Math.Min(255, (int)(150f * ((float)HudOpacity / 100f))), BorderColor);
				float borderWidth = _isDraggingHud ? 2f : 1.5f;
				using Pen borderPen = new Pen(borderColor, borderWidth);
				if (isFloating)
				{
					RectangleF floatingBorderRect = new RectangleF(hudRect.X + 1f, hudRect.Y + 1f, Math.Max(1f, hudRect.Width - 2f), Math.Max(1f, hudRect.Height - 2f));
					using (GraphicsPath borderPath = CreateRoundedRectPath(floatingBorderRect, Math.Max(1, (int)(8f * scale) - 1)))
					{
						g.DrawPath(borderPen, borderPath);
					}
				}
				else
				{
					g.DrawPath(borderPen, path);
				}
			}
			float colWidth = hudWidth / 3f;
			float matrixTop = hudY + tapeHeight;
			float nameColWidth = hudWidth * 0.20f;
			float metricColWidth = (hudWidth - nameColWidth) / 3f;
			using (Pen separatorPen = new Pen(Color.FromArgb((int)(30.599998f * ((float)HudOpacity / 100f)), SeparatorColor), 1f))
			{
				for (int colIdx = 1; colIdx <= 2; colIdx++)
				{
					g.DrawLine(separatorPen, hudX + (float)colIdx * colWidth, hudY + 15f * scale, hudX + (float)colIdx * colWidth, hudY + tapeHeight - 5f * scale);
				}
				if (ShowOptionsRow)
				{
					g.DrawLine(separatorPen, hudX + 15f * scale, matrixTop, hudX + hudWidth - 15f * scale, matrixTop);
					for (int metricIdx = 0; metricIdx < 3; metricIdx++)
					{
						float sepX = hudX + nameColWidth + (float)metricIdx * metricColWidth;
						g.DrawLine(separatorPen, sepX, matrixTop + 4f * scale, sepX, hudY + baseHudHeight - 3f * scale);
					}
					for (int rowIdx = 0; rowIdx < assetNames.Count; rowIdx++)
					{
						float lineY = matrixTop + matrixHeaderHeight + (float)rowIdx * matrixRowHeight;
						g.DrawLine(separatorPen, hudX + 15f * scale, lineY, hudX + hudWidth - 15f * scale, lineY);
					}
					g.DrawLine(separatorPen, hudX + hudWidth * 0.5f, hudY + baseHudHeight + 4f * scale, hudX + hudWidth * 0.5f, hudY + hudHeight - 6f * scale);
				}
				g.DrawLine(separatorPen, hudX + 12f * scale, hudY + baseHudHeight, hudX + hudWidth - 12f * scale, hudY + baseHudHeight);
			}

			string chartSymbolName = GetActiveSymbol()?.Name;
			if (string.IsNullOrEmpty(chartSymbolName))
			{
				chartSymbolName = _lastKnownSymbolName;
			}
			else
			{
				_lastKnownSymbolName = chartSymbolName;
			}

			float heightRatio = rowHeight / (75f * scale);
			using (Font labelFont = new Font("Segoe UI", Math.Max(5f, 10f * scale * heightRatio), FontStyle.Regular))
			{
				using Font timeFont = new Font("Segoe UI", Math.Max(5f, 10f * scale * heightRatio), FontStyle.Bold);
				using Font valueFont = new Font("Segoe UI", Math.Max(8f, 22f * scale * heightRatio), FontStyle.Bold);
				using SolidBrush labelBrush = new SolidBrush(Color.FromArgb(alpha, LabelColor));
				using SolidBrush timeBrush = new SolidBrush(Color.FromArgb(alpha, TimeColor));
				float cellPaddingX = 15f * scale;
				float maxValueWidth = colWidth - 10f * scale;
				float labelOffsetY = 10f * scale * heightRatio;
				float valueOffsetY = 26f * scale * heightRatio;
				float row1Y = hudY;
				float col1X = hudX + cellPaddingX;
				g.DrawString("DELTA /", labelFont, labelBrush, col1X, row1Y + labelOffsetY);
				float deltaLabelW = g.MeasureString("DELTA /", labelFont).Width + 2f * scale;
				g.DrawString($"{HudDeltaInterval}s", timeFont, timeBrush, col1X + deltaLabelW, row1Y + labelOffsetY);
				using (SolidBrush deltaBrush = new SolidBrush(Color.FromArgb(alpha, deltaDirectionColor)))
				{
					string deltaText = ((deltaSum > 0.0) ? "+" : "") + FormatVolumeNumber(deltaSum);
					DrawAutoFitText(g, deltaText, valueFont, deltaBrush, col1X - 2f * scale, row1Y + valueOffsetY, maxValueWidth, scale);
				}
				bool isVel1Flashing = EnableHudAlertFlash && (utcNow - _lastVel1AlertUtc).TotalSeconds < 2.0;
				float col2X = hudX + colWidth + cellPaddingX;
				string vol1Label = isVel1Flashing ? "VOL 🔔 /" : "VOL /";
				using (SolidBrush vol1LblBrush = new SolidBrush(isVel1Flashing ? Color.FromArgb(alpha, 255, 215, 0) : Color.FromArgb(alpha, LabelColor)))
				{
					g.DrawString(vol1Label, labelFont, vol1LblBrush, col2X, row1Y + labelOffsetY);
				}
				float vol1LabelW = g.MeasureString(vol1Label, labelFont).Width + 2f * scale;
				g.DrawString($"{HudVelocityInterval}s", timeFont, timeBrush, col2X + vol1LabelW, row1Y + labelOffsetY);
				using (SolidBrush vol1Brush = new SolidBrush(isVel1Flashing ? Color.FromArgb(alpha, 255, 215, 0) : Color.FromArgb(alpha, Vol1Color)))
				{
					DrawAutoFitText(g, FormatVolumeNumber(vol1Sum), valueFont, vol1Brush, col2X - 2f * scale, row1Y + valueOffsetY, maxValueWidth, scale);
				}
				bool isVel2Flashing = EnableHudAlertFlash && (utcNow - _lastVel2AlertUtc).TotalSeconds < 2.0;
				float col3X = hudX + 2f * colWidth + cellPaddingX;
				string vol2Label = isVel2Flashing ? "VOL 🔔 /" : "VOL /";
				using (SolidBrush vol2LblBrush = new SolidBrush(isVel2Flashing ? Color.FromArgb(alpha, 255, 215, 0) : Color.FromArgb(alpha, LabelColor)))
				{
					g.DrawString(vol2Label, labelFont, vol2LblBrush, col3X, row1Y + labelOffsetY);
				}
				float vol2LabelW = g.MeasureString(vol2Label, labelFont).Width + 2f * scale;
				g.DrawString($"{HudVelocityInterval2}s", timeFont, timeBrush, col3X + vol2LabelW, row1Y + labelOffsetY);
				using (SolidBrush vol2Brush = new SolidBrush(isVel2Flashing ? Color.FromArgb(alpha, 255, 215, 0) : Color.FromArgb(alpha, Vol2Color)))
				{
					DrawAutoFitText(g, FormatVolumeNumber(vol2Sum), valueFont, vol2Brush, col3X - 2f * scale, row1Y + valueOffsetY, maxValueWidth, scale);
				}
				if (ShowOptionsRow)
				{
					// SPEC-024: matriz multiactivo (encabezado + 1 fila por activo, solo porcentaje coloreado).
					using Font nameFont = new Font("Segoe UI", Math.Max(6f, 11f * scale), FontStyle.Bold);
					using Font pctFont = new Font("Segoe UI", Math.Max(6f, 12f * scale), FontStyle.Bold);
					using StringFormat centerFormat = new StringFormat
					{
						Alignment = StringAlignment.Center,
						LineAlignment = StringAlignment.Center,
						Trimming = StringTrimming.EllipsisCharacter,
						FormatFlags = StringFormatFlags.NoWrap
					};
					using SolidBrush nameBrush = new SolidBrush(Color.FromArgb(alpha, TimeColor));

					void DrawMetricHeader(string metricLabel, int seconds, int metricIdx)
					{
						float cellX = hudX + nameColWidth + (float)metricIdx * metricColWidth;
						string timeText = $"{seconds}s";
						float metricLabelW = g.MeasureString(metricLabel, labelFont).Width;
						float timeW = g.MeasureString(timeText, timeFont).Width;
						float totalW = metricLabelW + 2f * scale + timeW;
						float startX = cellX + Math.Max(2f * scale, (metricColWidth - totalW) / 2f);
						float textY = matrixTop + Math.Max(0f, (matrixHeaderHeight - (float)labelFont.Height) / 2f);
						g.DrawString(metricLabel, labelFont, labelBrush, startX, textY);
						g.DrawString(timeText, timeFont, timeBrush, startX + metricLabelW + 2f * scale, textY);
					}

					void DrawPctCell(bool hasFlow, float ratio, bool isSpike, int metricIdx, float cellY)
					{
						string pctText;
						Color pctColor;
						if (!hasFlow)
						{
							pctText = "--";
							pctColor = Color.DarkGray;
						}
						else if (ratio >= 0.5f)
						{
							int pct = (int)Math.Round(ratio * 100f);
							pctText = $"{pct}%";
							pctColor = (pct == 50) ? Color.DarkGray : AskColor;
						}
						else
						{
							int pct = (int)Math.Round((1f - ratio) * 100f);
							pctText = $"{pct}%";
							pctColor = BidColor;
						}
						if (hasFlow && isSpike)
						{
							pctText += "⚡";
						}
						RectangleF cellRect = new RectangleF(hudX + nameColWidth + (float)metricIdx * metricColWidth, cellY, metricColWidth, matrixRowHeight);
						using (SolidBrush pctBrush = new SolidBrush(Color.FromArgb(alpha, pctColor)))
						{
							g.DrawString(pctText, pctFont, pctBrush, cellRect, centerFormat);
						}
					}

					g.DrawString(chartSymbolName ?? "", nameFont, nameBrush, new RectangleF(hudX, matrixTop, nameColWidth, matrixHeaderHeight), centerFormat);
					DrawMetricHeader("KINETIC /", KineticIntervalSeconds, 0);
					DrawMetricHeader("DEX /", DexIntervalSeconds, 1);
					DrawMetricHeader("VANNA /", VannaIntervalSeconds, 2);
					for (int rowIdx = 0; rowIdx < assetNames.Count; rowIdx++)
					{
						float cellY = matrixTop + matrixHeaderHeight + (float)rowIdx * matrixRowHeight;
						g.DrawString(assetNames[rowIdx], nameFont, nameBrush, new RectangleF(hudX, cellY, nameColWidth, matrixRowHeight), centerFormat);
						AssetMetricsView view = views[rowIdx];
						DrawPctCell(view.KineticFlow, view.KineticRatio, view.KineticSpike, 0, cellY);
						DrawPctCell(view.DexFlow, view.DexRatio, view.DexSpike, 1, cellY);
						DrawPctCell(view.VannaFlow, view.VannaRatio, view.VannaSpike, 2, cellY);
					}
				}
			}
			// Footer Status Bar
			float footerY = hudY + baseHudHeight;
			float footerTextY = footerY + 2f * scale;
			float footerFontSize = Math.Max(6f, 11f * scale);
			using (Font footerFont = new Font("Segoe UI", footerFontSize, FontStyle.Regular))
			{
				bool isConnected = _rtdClient?.IsConnected ?? false;
				int topicCount = _rtdClient?.TopicCount ?? 0;
				double secSinceData = _rtdClient?.SecondsSinceLastData ?? -1.0;
				string statusText;
				Color statusColor;

				if (!ShowOptionsRow)
				{
					statusText = "○ Options Off";
					statusColor = Color.FromArgb(140, 145, 155);
				}
				else if (_rtdClient == null || !isConnected)
				{
					statusText = "○ Reconnecting (2s)...";
					statusColor = Color.FromArgb(255, 60, 60);
				}
				else if (topicCount == 0 || !anyBaselineEstablished)
				{
					statusText = "● Syncing strikes...";
					statusColor = Color.FromArgb(255, 165, 0);
				}
				else if (secSinceData > 45.0)
				{
					statusText = $"▲ TOS ({topicCount} top) · {(int)secSinceData}s";
					statusColor = Color.FromArgb(255, 210, 0);
				}
				else
				{
					string secText = (secSinceData >= 0.0 && secSinceData < 10.0) ? $" · {secSinceData:0.0}s" : (secSinceData >= 10.0 ? $" · {(int)secSinceData}s" : "");
					statusText = $"● TOS ({topicCount} top){secText}";
					statusColor = Color.FromArgb(0, 220, 120);
				}

				if (!ShowOptionsRow)
				{
					using (SolidBrush leftBrush = new SolidBrush(Color.FromArgb(alpha, 160, 165, 175)))
					{
						g.DrawString($"{chartSymbolName} · Tape Only", footerFont, leftBrush, hudX + 12f * scale, footerTextY);
					}
				}
				else
				{
					// SPEC-024: barra de progreso de % de confluencia general (pie izquierdo).
					float barX = hudX + 12f * scale;
					float barY = footerY + 4f * scale;
					float barW = hudWidth * 0.5f - 18f * scale;
					float barH = 19f * scale;
					RectangleF barRect = new RectangleF(barX, barY, barW, barH);
					int barRadius = (int)Math.Max(2f, 4f * scale);
					using (GraphicsPath barPath = CreateRoundedRectPath(barRect, barRadius))
					using (SolidBrush barBgBrush = new SolidBrush(Color.FromArgb((int)(70f * ((float)HudOpacity / 100f)), 90, 95, 105)))
					{
						g.FillPath(barBgBrush, barPath);
					}
					Color barColor = generalIsCalls ? AskColor : BidColor;
					if (hasGeneralConfluence)
					{
						float fillW = barW * Math.Min(1f, Math.Max(0f, generalConfluence));
						if (fillW >= 2f)
						{
							RectangleF fillRect = new RectangleF(barX, barY, fillW, barH);
							using (GraphicsPath fillPath = CreateRoundedRectPath(fillRect, Math.Max(1, Math.Min(barRadius, (int)(fillW / 2f)))))
							using (SolidBrush fillBrush = new SolidBrush(Color.FromArgb((int)(190f * ((float)HudOpacity / 100f)), barColor)))
							{
								g.FillPath(fillBrush, fillPath);
							}
						}
					}
					bool isConfluenceFlashing = EnableHudAlertFlash && (utcNow - _lastConfluenceAlertUtc).TotalSeconds < 2.5;
					string barText;
					if (isConfluenceFlashing)
					{
						barText = isBullishOptionsConfluence ? "⚡ CONFLUENCIA ALCISTA ⚡" : "⚡ CONFLUENCIA BAJISTA ⚡";
					}
					else if (hasGeneralConfluence)
					{
						barText = $"{(int)Math.Round(generalConfluence * 100f)}% {(generalIsCalls ? "CALLS" : "PUTS")}";
					}
					else
					{
						barText = "CONFLUENCIA --";
					}
					using (Font barFont = new Font("Segoe UI", Math.Max(6f, 9f * scale), FontStyle.Bold))
					using (SolidBrush barTextBrush = new SolidBrush(Color.FromArgb(alpha, Color.White)))
					using (StringFormat barFormat = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
					{
						g.DrawString(barText, barFont, barTextBrush, barRect, barFormat);
					}
				}

				using (SolidBrush rightBrush = new SolidBrush(Color.FromArgb(alpha, statusColor)))
				{
					SizeF rightSize = g.MeasureString(statusText, footerFont);
					g.DrawString(statusText, footerFont, rightBrush, hudX + hudWidth - 12f * scale - rightSize.Width, footerTextY);
				}
			}

			float bottomBarY = hudY + hudHeight - 4f * scale;
			float bottomBarWidth = hudWidth - 24f * scale;
			RectangleF bottomBarRect = new RectangleF(hudX + 12f * scale, bottomBarY, bottomBarWidth, 2f * scale);
			using GraphicsPath bottomBarPath = CreateRoundedRectPath(bottomBarRect, (int)Math.Max(1f, 1f * scale));
			using SolidBrush bottomBarBrush = new SolidBrush(Color.FromArgb((int)(40f * ((float)HudOpacity / 100f)), deltaDirectionColor));
			g.FillPath(bottomBarBrush, bottomBarPath);
		}
	}
}


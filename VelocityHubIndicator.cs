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

			public double GexCall;

			public double GexPut;

			public double DexCall;

			public double DexPut;

			public double VannaCall;

			public double VannaPut;

			public double KineticEma;

			public double GexEma;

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

		// 3. Opciones 0DTE (Fila 2)
		private TosRtdClient _rtdClient;
		private InstrumentPreset _instrumentPreset;
		private string _rtdUnderlyingSymbol;
		private string _lastGexUnderlying;
		private double _currentAtmStrike;
		private bool _isChainSubscribed;
		private bool _isChainBaselineEstablished;
		private DateTime _chainSubscribedTimeUtc = DateTime.MinValue;
		private readonly List<(string callSym, string putSym)> _subscribedStrikePairs = new List<(string, string)>();
		private System.Timers.Timer _optionsPollTimer;
		private readonly Queue<OptionsMetricSnapshot> _optionsSnapshotsQueue = new Queue<OptionsMetricSnapshot>();
		private OptionsMetricSnapshot _latestOptionsSnapshot = new OptionsMetricSnapshot();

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
		[InputParameter("Mostrar Fila Opciones (GEX/KINETIC)", 11, -2147483648.0, 2147483647.0, 0.01, 2, null)]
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
		public int HudVelocityInterval { get; set; } = 5;

		[InputParameter("Intervalo Velocity 2 (s)", 22, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudVelocityInterval2 { get; set; } = 60;

		[InputParameter("Minutos Promedio Vol (m)", 23, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudAvgVolMinutes { get; set; } = 5;

		// =========================================================================
		// 3. Opciones 0DTE - Fila 2 (SortIndex 50..69)
		// =========================================================================
		[InputParameter("Símbolo Subyacente", 50, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public string GexUnderlying { get; set; } = "NDX";

		[InputParameter("Intervalo KINETIC (s)", 51, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int KineticIntervalSeconds { get; set; } = 60;

		[InputParameter("Intervalo GEX (s)", 52, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int GexIntervalSeconds { get; set; } = 60;

		[InputParameter("Intervalo DEX (s)", 53, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int DexIntervalSeconds { get; set; } = 60;

		[InputParameter("Intervalo VANNA (s)", 54, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int VannaIntervalSeconds { get; set; } = 60;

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
		public double HudScale { get; set; } = 0.60;

		[InputParameter("Ancho (Px)", 111, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudWidth { get; set; } = 640;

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
		public Color Vol2Color { get; set; } = Color.White;

		[InputParameter("Color Texto Avg Vol", 138, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color AvgVolColor { get; set; } = Color.FromArgb(255, 200, 50);

		[InputParameter("Color Etiquetas (Ej: DELTA)", 139, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color LabelColor { get; set; } = Color.DarkGray;

		[InputParameter("Color Tiempos (Ej: 60s)", 140, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color TimeColor { get; set; } = Color.WhiteSmoke;

		public override string ShortName => "Velocity HUB";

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
				SettingItem firstOwnInput = settings.FirstOrDefault((SettingItem item) => item.Name == "Mostrar Fila Opciones (GEX/KINETIC)");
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
			Name = "Velocity HUB";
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
						_lastGexUnderlying = GexUnderlying;
						_instrumentPreset = InstrumentPreset.GetByName(GexUnderlying);
						_rtdUnderlyingSymbol = _instrumentPreset?.GetRtdUnderlying() ?? GexUnderlying;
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
				_optionsSnapshotsQueue.Clear();
			}
			_isChainBaselineEstablished = false;
			_chainSubscribedTimeUtc = DateTime.MinValue;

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
				_optionsSnapshotsQueue.Clear();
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
			_isChainSubscribed = false;
			_isChainBaselineEstablished = false;
			_chainSubscribedTimeUtc = DateTime.MinValue;
			_currentAtmStrike = 0.0;
			_lastGexUnderlying = null;
			_subscribedStrikePairs.Clear();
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
		private void EnsureRtdClient()
		{
			if (_rtdClient == null)
			{
				_rtdClient = new TosRtdClient();
				_rtdClient.Start();
				if (!string.IsNullOrEmpty(_rtdUnderlyingSymbol))
				{
					_rtdClient.Subscribe("LAST", _rtdUnderlyingSymbol);
					_rtdClient.Subscribe("MARK", _rtdUnderlyingSymbol);
					_rtdClient.Subscribe("CLOSE", _rtdUnderlyingSymbol);
				}
			}
			else if (!_rtdClient.IsConnected)
			{
				_rtdClient.Start();
			}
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

		private void OnOptionsPollTimerElapsedCore()
		{
			if (_lastGexUnderlying == null || !string.Equals(GexUnderlying, _lastGexUnderlying, StringComparison.OrdinalIgnoreCase) || _instrumentPreset == null)
			{
				if (_instrumentPreset != null && _rtdClient != null)
				{
					string oldPrefix = _instrumentPreset.GetOptionUnsubscribePrefix();
					_rtdClient.UnsubscribePrefix(oldPrefix);
				}

				_currentAtmStrike = 0.0;
				_isChainSubscribed = false;
				_isChainBaselineEstablished = false;
				_chainSubscribedTimeUtc = DateTime.MinValue;
				_subscribedStrikePairs.Clear();
				lock (_dataLock)
				{
					_optionsSnapshotsQueue.Clear();
				}

				_lastGexUnderlying = GexUnderlying;
				_instrumentPreset = InstrumentPreset.GetByName(GexUnderlying);
				_rtdUnderlyingSymbol = _instrumentPreset?.GetRtdUnderlying() ?? GexUnderlying;

				if (_rtdClient != null && !string.IsNullOrEmpty(_rtdUnderlyingSymbol))
				{
					_rtdClient.Subscribe("LAST", _rtdUnderlyingSymbol);
					_rtdClient.Subscribe("MARK", _rtdUnderlyingSymbol);
					_rtdClient.Subscribe("CLOSE", _rtdUnderlyingSymbol);
				}
			}

			EnsureRtdClient();
			if (_rtdClient == null || !_rtdClient.IsConnected || _instrumentPreset == null)
			{
				return;
			}
			double spotPrice = 0.0;
			double markPrice;
			double closePrice;
			if (_rtdClient.Values.TryGetValue(_rtdUnderlyingSymbol + ":LAST", out var lastPrice) && lastPrice > 0.0)
			{
				spotPrice = lastPrice;
			}
			else if (_rtdClient.Values.TryGetValue(_rtdUnderlyingSymbol + ":MARK", out markPrice) && markPrice > 0.0)
			{
				spotPrice = markPrice;
			}
			else if (_rtdClient.Values.TryGetValue(_rtdUnderlyingSymbol + ":CLOSE", out closePrice) && closePrice > 0.0)
			{
				spotPrice = closePrice;
			}
			if (spotPrice <= 0.0)
			{
				return;
			}
			double candidateAtm = OptionSymbolBuilder.CalcATM(spotPrice, _instrumentPreset.StrikeInterval);
			if (_currentAtmStrike != 0.0 && Math.Abs(spotPrice - _currentAtmStrike) <= _instrumentPreset.StrikeInterval * 0.75)
			{
				candidateAtm = _currentAtmStrike;
			}
			if (!_isChainSubscribed || (candidateAtm != _currentAtmStrike && Math.Abs(spotPrice - _currentAtmStrike) > _instrumentPreset.StrikeInterval * 0.65))
			{
				_currentAtmStrike = candidateAtm;
				DateTime expDate = OptionSymbolBuilder.Get0DteExpiration(OptionSymbolBuilder.GetEasternTime());
				_subscribedStrikePairs.Clear();
				for (int i = -15; i <= 15; i++)
				{
					double strike = _currentAtmStrike + (double)i * _instrumentPreset.StrikeInterval;
					string callSymbol = OptionSymbolBuilder.BuildSymbol(_instrumentPreset, expDate, strike, OptionType.Call);
					string putSymbol = OptionSymbolBuilder.BuildSymbol(_instrumentPreset, expDate, strike, OptionType.Put);
					_subscribedStrikePairs.Add((callSymbol, putSymbol));
					string[] quoteTypes = new string[6] { "VOLUME", "BID", "ASK", "LAST", "GAMMA", "DELTA" };
					foreach (string quoteType in quoteTypes)
					{
						_rtdClient.Subscribe(quoteType, callSymbol);
						_rtdClient.Subscribe(quoteType, putSymbol);
					}
				}
				_isChainSubscribed = true;
				_isChainBaselineEstablished = false;
				_chainSubscribedTimeUtc = DateTime.UtcNow;
				lock (_dataLock)
				{
					_optionsSnapshotsQueue.Clear();
				}
			}
			double kineticCallSum = 0.0;
			double kineticPutSum = 0.0;
			double gexCallSum = 0.0;
			double gexPutSum = 0.0;
			double dexCallSum = 0.0;
			double dexPutSum = 0.0;
			double vannaCallSum = 0.0;
			double vannaPutSum = 0.0;
			foreach (var (callSym, putSym) in _subscribedStrikePairs)
			{
				_rtdClient.Values.TryGetValue(callSym + ":BID", out var callBid);
				_rtdClient.Values.TryGetValue(callSym + ":ASK", out var callAsk);
				_rtdClient.Values.TryGetValue(callSym + ":VOLUME", out var callVolume);
				_rtdClient.Values.TryGetValue(callSym + ":GAMMA", out var callGamma);
				_rtdClient.Values.TryGetValue(callSym + ":DELTA", out var callDelta);
				_rtdClient.Values.TryGetValue(putSym + ":BID", out var putBid);
				_rtdClient.Values.TryGetValue(putSym + ":ASK", out var putAsk);
				_rtdClient.Values.TryGetValue(putSym + ":VOLUME", out var putVolume);
				_rtdClient.Values.TryGetValue(putSym + ":GAMMA", out var putGamma);
				_rtdClient.Values.TryGetValue(putSym + ":DELTA", out var putDelta);
				double callMid = (callBid + callAsk) / 2.0;
				double putMid = (putBid + putAsk) / 2.0;
				double contractMultiplier = _instrumentPreset.ContractMultiplier;
				double callHarmonic = ((callBid + callAsk != 0.0) ? (callBid * callAsk / (callBid + callAsk)) : callMid);
				double callWeightedVol = ((callHarmonic != 0.0) ? (callVolume * (callMid / callHarmonic)) : callVolume);
				kineticCallSum += ((callWeightedVol < 20000000.0 && callMid > 0.0) ? (callWeightedVol * contractMultiplier * callMid) : 0.0);
				double putHarmonic = ((putBid + putAsk != 0.0) ? (putBid * putAsk / (putBid + putAsk)) : putMid);
				double putWeightedVol = ((putHarmonic != 0.0) ? (putVolume * (putMid / putHarmonic)) : putVolume);
				kineticPutSum += ((putWeightedVol < 20000000.0 && putMid > 0.0) ? (putWeightedVol * contractMultiplier * putMid) : 0.0);
				double effectiveCallGamma = ((callGamma == 0.0) ? 0.001 : callGamma);
				double effectivePutGamma = ((putGamma == 0.0) ? 0.001 : putGamma);
				gexCallSum += callVolume * Math.Abs(effectiveCallGamma) * spotPrice * spotPrice * 0.01 * contractMultiplier;
				gexPutSum += putVolume * Math.Abs(effectivePutGamma) * spotPrice * spotPrice * 0.01 * contractMultiplier;
				dexCallSum += callVolume * Math.Abs(callDelta) * spotPrice * 0.01 * contractMultiplier;
				dexPutSum += putVolume * Math.Abs(putDelta) * spotPrice * 0.01 * contractMultiplier;
				double callVannaBase = callVolume * Math.Abs(callDelta) * 0.01;
				double putVannaBase = putVolume * Math.Abs(putDelta) * 0.01;
				vannaCallSum += callVannaBase * spotPrice * 0.01 * contractMultiplier;
				vannaPutSum += putVannaBase * spotPrice * 0.01 * contractMultiplier;
			}
			int populatedStrikes = 0;
			foreach (var (callSym, putSym) in _subscribedStrikePairs)
			{
				if (_rtdClient.Values.ContainsKey(callSym + ":VOLUME") || _rtdClient.Values.ContainsKey(callSym + ":BID") ||
					_rtdClient.Values.ContainsKey(putSym + ":VOLUME") || _rtdClient.Values.ContainsKey(putSym + ":BID"))
				{
					populatedStrikes++;
				}
			}

			bool isWarmupReady = (populatedStrikes >= (int)(_subscribedStrikePairs.Count * 0.70)) ||
				(_chainSubscribedTimeUtc != DateTime.MinValue && (DateTime.UtcNow - _chainSubscribedTimeUtc).TotalSeconds >= 3.0);

			if (!isWarmupReady)
			{
				return;
			}

			if (!_isChainBaselineEstablished)
			{
				lock (_dataLock)
				{
					_optionsSnapshotsQueue.Clear();
					OptionsMetricSnapshot baselineSnapshot = new OptionsMetricSnapshot
					{
						TimestampUtc = DateTime.UtcNow,
						KineticCall = kineticCallSum,
						KineticPut = kineticPutSum,
						GexCall = gexCallSum,
						GexPut = gexPutSum,
						DexCall = dexCallSum,
						DexPut = dexPutSum,
						VannaCall = vannaCallSum,
						VannaPut = vannaPutSum,
						KineticEma = 0.0,
						GexEma = 0.0,
						DexEma = 0.0,
						VannaEma = 0.0
					};
					_optionsSnapshotsQueue.Enqueue(baselineSnapshot);
					_latestOptionsSnapshot = baselineSnapshot;
					_isChainBaselineEstablished = true;
				}
				return;
			}
			lock (_dataLock)
			{
				DateTime utcNow = DateTime.UtcNow;
				DateTime kineticCutoff = utcNow.AddSeconds(-KineticIntervalSeconds);
				DateTime gexCutoff = utcNow.AddSeconds(-GexIntervalSeconds);
				DateTime dexCutoff = utcNow.AddSeconds(-DexIntervalSeconds);
				DateTime vannaCutoff = utcNow.AddSeconds(-VannaIntervalSeconds);

				OptionsMetricSnapshot kineticRef = ((_optionsSnapshotsQueue.Count > 0) ? _optionsSnapshotsQueue.OrderBy(s => Math.Abs((s.TimestampUtc - kineticCutoff).TotalMilliseconds)).First() : null);
				OptionsMetricSnapshot gexRef = ((_optionsSnapshotsQueue.Count > 0) ? _optionsSnapshotsQueue.OrderBy(s => Math.Abs((s.TimestampUtc - gexCutoff).TotalMilliseconds)).First() : null);
				OptionsMetricSnapshot dexRef = ((_optionsSnapshotsQueue.Count > 0) ? _optionsSnapshotsQueue.OrderBy(s => Math.Abs((s.TimestampUtc - dexCutoff).TotalMilliseconds)).First() : null);
				OptionsMetricSnapshot vannaRef = ((_optionsSnapshotsQueue.Count > 0) ? _optionsSnapshotsQueue.OrderBy(s => Math.Abs((s.TimestampUtc - vannaCutoff).TotalMilliseconds)).First() : null);

				double currentKinetic = kineticCallSum + kineticPutSum;
				double currentGex = gexCallSum + gexPutSum;
				double currentDex = dexCallSum + dexPutSum;
				double currentVanna = vannaCallSum + vannaPutSum;

				double kineticTotal = (kineticRef != null) ? Math.Max(0.0, currentKinetic - (kineticRef.KineticCall + kineticRef.KineticPut)) : 0.0;
				double gexTotal = (gexRef != null) ? Math.Max(0.0, currentGex - (gexRef.GexCall + gexRef.GexPut)) : 0.0;
				double dexTotal = (dexRef != null) ? Math.Max(0.0, currentDex - (dexRef.DexCall + dexRef.DexPut)) : 0.0;
				double vannaTotal = (vannaRef != null) ? Math.Max(0.0, currentVanna - (vannaRef.VannaCall + vannaRef.VannaPut)) : 0.0;

				OptionsMetricSnapshot currentSnapshot = new OptionsMetricSnapshot
				{
					TimestampUtc = utcNow,
					KineticCall = kineticCallSum,
					KineticPut = kineticPutSum,
					GexCall = gexCallSum,
					GexPut = gexPutSum,
					DexCall = dexCallSum,
					DexPut = dexPutSum,
					VannaCall = vannaCallSum,
					VannaPut = vannaPutSum
				};
				OptionsMetricSnapshot previousSnapshot = ((_optionsSnapshotsQueue.Count > 0) ? _optionsSnapshotsQueue.Last() : null);
				if (previousSnapshot != null)
				{
					currentSnapshot.KineticEma = 0.1 * kineticTotal + 0.9 * previousSnapshot.KineticEma;
					currentSnapshot.GexEma = 0.1 * gexTotal + 0.9 * previousSnapshot.GexEma;
					currentSnapshot.DexEma = 0.1 * dexTotal + 0.9 * previousSnapshot.DexEma;
					currentSnapshot.VannaEma = 0.1 * vannaTotal + 0.9 * previousSnapshot.VannaEma;
				}
				else
				{
					currentSnapshot.KineticEma = kineticTotal;
					currentSnapshot.GexEma = gexTotal;
					currentSnapshot.DexEma = dexTotal;
					currentSnapshot.VannaEma = vannaTotal;
				}
				_optionsSnapshotsQueue.Enqueue(currentSnapshot);
				_latestOptionsSnapshot = currentSnapshot;
				EvaluateAlertsFromTimer(utcNow);
			}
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

		private (bool isBullish, bool isBearish) EvaluateOptionsConfluenceWithHysteresis(float kineticRatio, float gexRatio, float dexRatio, float vannaRatio, bool hasOptionsData)
		{
			if (!hasOptionsData)
			{
				_isBullishConfluenceRetained = false;
				_isBearishConfluenceRetained = false;
				return (false, false);
			}

			float entryBullish = (float)ConfluenceThreshold / 100f;
			float exitBullish = (float)Math.Min(ConfluenceRetentionThreshold, ConfluenceThreshold - 5) / 100f;
			float entryBearish = 1f - entryBullish;
			float exitBearish = 1f - exitBullish;

			bool meetsBullishEntry = kineticRatio >= entryBullish && gexRatio >= entryBullish && dexRatio >= entryBullish && vannaRatio >= entryBullish;
			bool meetsBullishRetention = kineticRatio >= exitBullish && gexRatio >= exitBullish && dexRatio >= exitBullish && vannaRatio >= exitBullish;

			if (_isBullishConfluenceRetained)
			{
				_isBullishConfluenceRetained = meetsBullishRetention;
			}
			else
			{
				_isBullishConfluenceRetained = meetsBullishEntry;
			}

			bool meetsBearishEntry = kineticRatio <= entryBearish && gexRatio <= entryBearish && dexRatio <= entryBearish && vannaRatio <= entryBearish;
			bool meetsBearishRetention = kineticRatio <= exitBearish && gexRatio <= exitBearish && dexRatio <= exitBearish && vannaRatio <= exitBearish;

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

		private void CheckAlerts(double vol1Sum, double vol2Sum, double deltaSum, float kineticRatio, float gexRatio, float dexRatio, float vannaRatio, bool hasOptionsData, DateTime utcNow)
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
				(bool isBullishOptions, bool isBearishOptions) = EvaluateOptionsConfluenceWithHysteresis(kineticRatio, gexRatio, dexRatio, vannaRatio, hasOptionsData);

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
				Math.Max((double)HudDeltaInterval, HudAvgVolMinutes * 60.0));
		}

		private void EvaluateAlertsFromTimer(DateTime utcNow)
		{
			if (!EnableHudVelocityAlert1 && !EnableHudVelocityAlert2 && !EnableConfluenceAlert)
			{
				return;
			}

			// SPEC-020: no recortar por debajo de la ventana más larga (incluye VOL 5m), o RenderHud pierde datos.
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

			float kineticRatio = 0.5f;
			float gexRatio = 0.5f;
			float dexRatio = 0.5f;
			float vannaRatio = 0.5f;
			bool hasOptionsData = false;

			if (_isChainBaselineEstablished && _optionsSnapshotsQueue.Count > 0)
			{
				DateTime kineticCutoff = utcNow.AddSeconds(-KineticIntervalSeconds);
				DateTime gexCutoff = utcNow.AddSeconds(-GexIntervalSeconds);
				DateTime dexCutoff = utcNow.AddSeconds(-DexIntervalSeconds);
				DateTime vannaCutoff = utcNow.AddSeconds(-VannaIntervalSeconds);

				List<OptionsMetricSnapshot> snapshots = _optionsSnapshotsQueue.ToList();
				OptionsMetricSnapshot latest = snapshots.LastOrDefault();
				OptionsMetricSnapshot kRef = snapshots.OrderBy(s => Math.Abs((s.TimestampUtc - kineticCutoff).TotalMilliseconds)).FirstOrDefault();
				OptionsMetricSnapshot gRef = snapshots.OrderBy(s => Math.Abs((s.TimestampUtc - gexCutoff).TotalMilliseconds)).FirstOrDefault();
				OptionsMetricSnapshot dRef = snapshots.OrderBy(s => Math.Abs((s.TimestampUtc - dexCutoff).TotalMilliseconds)).FirstOrDefault();
				OptionsMetricSnapshot vRef = snapshots.OrderBy(s => Math.Abs((s.TimestampUtc - vannaCutoff).TotalMilliseconds)).FirstOrDefault();

				if (latest != null)
				{
					hasOptionsData = latest.KineticCall != 0.0 || latest.KineticPut != 0.0 || latest.GexCall != 0.0 || latest.GexPut != 0.0;
					if (kRef != null)
					{
						double c = Math.Max(0.0, latest.KineticCall - kRef.KineticCall);
						double p = Math.Max(0.0, latest.KineticPut - kRef.KineticPut);
						if (c + p > 0.0) kineticRatio = (float)(c / (c + p));
					}
					if (gRef != null)
					{
						double c = Math.Max(0.0, latest.GexCall - gRef.GexCall);
						double p = Math.Max(0.0, latest.GexPut - gRef.GexPut);
						if (c + p > 0.0) gexRatio = (float)(c / (c + p));
					}
					if (dRef != null)
					{
						double c = Math.Max(0.0, latest.DexCall - dRef.DexCall);
						double p = Math.Max(0.0, latest.DexPut - dRef.DexPut);
						if (c + p > 0.0) dexRatio = (float)(c / (c + p));
					}
					if (vRef != null)
					{
						double c = Math.Max(0.0, latest.VannaCall - vRef.VannaCall);
						double p = Math.Max(0.0, latest.VannaPut - vRef.VannaPut);
						if (c + p > 0.0) vannaRatio = (float)(c / (c + p));
					}
				}
			}

			CheckAlerts(vol1Sum, vol2Sum, deltaSum, kineticRatio, gexRatio, dexRatio, vannaRatio, hasOptionsData, utcNow);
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
			double avgVolSum = 0.0;
			DateTime utcNow = DateTime.UtcNow;
			DateTime vel1Cutoff = utcNow.AddSeconds(-HudVelocityInterval);
			DateTime deltaCutoff = utcNow.AddSeconds(-HudDeltaInterval);
			DateTime vel2Cutoff = utcNow.AddSeconds(-HudVelocityInterval2);
			DateTime avgVolCutoff = utcNow.AddMinutes(-HudAvgVolMinutes);
			DateTime oldestTickCutoff = vel1Cutoff;
			if (deltaCutoff < oldestTickCutoff)
			{
				oldestTickCutoff = deltaCutoff;
			}
			if (vel2Cutoff < oldestTickCutoff)
			{
				oldestTickCutoff = vel2Cutoff;
			}
			if (avgVolCutoff < oldestTickCutoff)
			{
				oldestTickCutoff = avgVolCutoff;
			}
			DateTime kineticCutoff = utcNow.AddSeconds(-KineticIntervalSeconds);
			DateTime gexCutoff = utcNow.AddSeconds(-GexIntervalSeconds);
			DateTime dexCutoff = utcNow.AddSeconds(-DexIntervalSeconds);
			DateTime vannaCutoff = utcNow.AddSeconds(-VannaIntervalSeconds);
			double kineticCallDelta = 0.0;
			double kineticPutDelta = 0.0;
			double gexCallDelta = 0.0;
			double gexPutDelta = 0.0;
			double dexCallDelta = 0.0;
			double dexPutDelta = 0.0;
			double vannaCallDelta = 0.0;
			double vannaPutDelta = 0.0;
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
					if (tick.Item1 >= avgVolCutoff)
					{
						avgVolSum += tick.Item2;
					}
				}
				DateTime oldestOptionCutoff = kineticCutoff;
				if (gexCutoff < oldestOptionCutoff)
				{
					oldestOptionCutoff = gexCutoff;
				}
				if (dexCutoff < oldestOptionCutoff)
				{
					oldestOptionCutoff = dexCutoff;
				}
				if (vannaCutoff < oldestOptionCutoff)
				{
					oldestOptionCutoff = vannaCutoff;
				}
				while (_optionsSnapshotsQueue.Count > 0 && _optionsSnapshotsQueue.Peek().TimestampUtc < oldestOptionCutoff)
				{
					_optionsSnapshotsQueue.Dequeue();
				}
				List<OptionsMetricSnapshot> snapshots = _optionsSnapshotsQueue.ToList();
				OptionsMetricSnapshot latestSnapshot = snapshots.LastOrDefault();
				OptionsMetricSnapshot kineticRef = ((snapshots.Count > 0) ? snapshots.OrderBy((OptionsMetricSnapshot s) => Math.Abs((s.TimestampUtc - kineticCutoff).TotalMilliseconds)).First() : null);
				OptionsMetricSnapshot gexRef = ((snapshots.Count > 0) ? snapshots.OrderBy((OptionsMetricSnapshot s) => Math.Abs((s.TimestampUtc - gexCutoff).TotalMilliseconds)).First() : null);
				OptionsMetricSnapshot dexRef = ((snapshots.Count > 0) ? snapshots.OrderBy((OptionsMetricSnapshot s) => Math.Abs((s.TimestampUtc - dexCutoff).TotalMilliseconds)).First() : null);
				OptionsMetricSnapshot vannaRef = ((snapshots.Count > 0) ? snapshots.OrderBy((OptionsMetricSnapshot s) => Math.Abs((s.TimestampUtc - vannaCutoff).TotalMilliseconds)).First() : null);
				if (latestSnapshot != null && _isChainBaselineEstablished)
				{
					if (kineticRef != null)
					{
						kineticCallDelta = Math.Max(0.0, latestSnapshot.KineticCall - kineticRef.KineticCall);
						kineticPutDelta = Math.Max(0.0, latestSnapshot.KineticPut - kineticRef.KineticPut);
					}
					if (gexRef != null)
					{
						gexCallDelta = Math.Max(0.0, latestSnapshot.GexCall - gexRef.GexCall);
						gexPutDelta = Math.Max(0.0, latestSnapshot.GexPut - gexRef.GexPut);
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
			}
			bool hasKineticData = _latestOptionsSnapshot.KineticCall != 0.0 || _latestOptionsSnapshot.KineticPut != 0.0;
			bool hasGexData = _latestOptionsSnapshot.GexCall != 0.0 || _latestOptionsSnapshot.GexPut != 0.0;
			bool hasDexData = _latestOptionsSnapshot.DexCall != 0.0 || _latestOptionsSnapshot.DexPut != 0.0;
			bool hasVannaData = _latestOptionsSnapshot.VannaCall != 0.0 || _latestOptionsSnapshot.VannaPut != 0.0;
			(string, Color, float) kineticCell = FormatOptionMetricCell(kineticCallDelta, kineticPutDelta, hasKineticData, _latestOptionsSnapshot.KineticEma);
			(string, Color, float) gexCell = FormatOptionMetricCell(gexCallDelta, gexPutDelta, hasGexData, _latestOptionsSnapshot.GexEma);
			(string, Color, float) dexCell = FormatOptionMetricCell(dexCallDelta, dexPutDelta, hasDexData, _latestOptionsSnapshot.DexEma);
			(string, Color, float) vannaCell = FormatOptionMetricCell(vannaCallDelta, vannaPutDelta, hasVannaData, _latestOptionsSnapshot.VannaEma);
			if (HudAvgVolMinutes > 0)
			{
				_ = avgVolSum / (double)HudAvgVolMinutes;
			}
			(bool isBullishOptionsConfluence, bool isBearishOptionsConfluence) = EvaluateOptionsConfluenceWithHysteresis(kineticCell.Item3, gexCell.Item3, dexCell.Item3, vannaCell.Item3, hasKineticData);
			CheckAlerts(vol1Sum, vol2Sum, deltaSum, kineticCell.Item3, gexCell.Item3, dexCell.Item3, vannaCell.Item3, hasKineticData, utcNow);
			float scale = (float)HudScale;
			float hudWidth = (float)HudWidth * scale;
			float baseHudHeight = (ShowOptionsRow ? ((float)HudHeight * scale) : ((float)HudHeight / 2f * scale));
			float footerHeight = 28f * scale;
			float hudHeight = baseHudHeight + footerHeight;
			float rowHeight = (ShowOptionsRow ? (baseHudHeight / 2f) : baseHudHeight);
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
			float colWidth = hudWidth / 4f;
			using (Pen separatorPen = new Pen(Color.FromArgb((int)(30.599998f * ((float)HudOpacity / 100f)), SeparatorColor), 1f))
			{
				for (int colIdx = 1; colIdx <= 3; colIdx++)
				{
					g.DrawLine(separatorPen, hudX + (float)colIdx * colWidth, hudY + 15f * scale, hudX + (float)colIdx * colWidth, hudY + baseHudHeight - 5f * scale);
				}
				if (ShowOptionsRow)
				{
					g.DrawLine(separatorPen, hudX + 15f * scale, hudY + rowHeight, hudX + hudWidth - 15f * scale, hudY + rowHeight);
				}
				g.DrawLine(separatorPen, hudX + 12f * scale, hudY + baseHudHeight, hudX + hudWidth - 12f * scale, hudY + baseHudHeight);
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
				float col4X = hudX + 3f * colWidth + cellPaddingX;
				g.DrawString("VOL /", labelFont, labelBrush, col4X, row1Y + labelOffsetY);
				float vol3LabelW = g.MeasureString("VOL /", labelFont).Width + 2f * scale;
				g.DrawString($"{HudAvgVolMinutes}m", timeFont, timeBrush, col4X + vol3LabelW, row1Y + labelOffsetY);
				using (SolidBrush avgVolBrush = new SolidBrush(Color.FromArgb(alpha, AvgVolColor)))
				{
					DrawAutoFitText(g, FormatVolumeNumber(avgVolSum), valueFont, avgVolBrush, col4X - 2f * scale, row1Y + valueOffsetY, maxValueWidth, scale);
				}
				if (ShowOptionsRow)
				{
					float row2Y = hudY + rowHeight;

					void DrawOptionRatio(float ratio, bool hasData, float colRightX)
					{
						if (!hasData)
						{
							return;
						}
						string ratioText;
						Color ratioColor;
						if (ratio >= 0.5f)
						{
							int pct = (int)Math.Round(ratio * 100f);
							ratioText = $"{pct}%";
							ratioColor = (pct == 50) ? Color.DarkGray : AskColor;
						}
						else
						{
							int pct = (int)Math.Round((1f - ratio) * 100f);
							ratioText = $"{pct}%";
							ratioColor = BidColor;
						}
						SizeF ratioSize = g.MeasureString(ratioText, timeFont);
						float rX = colRightX - cellPaddingX - ratioSize.Width;
						using (SolidBrush ratioBrush = new SolidBrush(Color.FromArgb(alpha, ratioColor)))
						{
							g.DrawString(ratioText, timeFont, ratioBrush, rX, row2Y + labelOffsetY);
						}
					}

					float optCol1X = hudX + cellPaddingX;
					g.DrawString("KINETIC /", labelFont, labelBrush, optCol1X, row2Y + labelOffsetY);
					float kineticLabelW = g.MeasureString("KINETIC /", labelFont).Width + 2f * scale;
					g.DrawString($"{KineticIntervalSeconds}s", timeFont, timeBrush, optCol1X + kineticLabelW, row2Y + labelOffsetY);
					DrawOptionRatio(kineticCell.Item3, hasKineticData, hudX + colWidth);
					using (SolidBrush kineticBrush = new SolidBrush(Color.FromArgb(alpha, kineticCell.Item2)))
					{
						DrawAutoFitText(g, kineticCell.Item1, valueFont, kineticBrush, optCol1X - 2f * scale, row2Y + valueOffsetY, maxValueWidth, scale);
					}
					float optCol2X = hudX + colWidth + cellPaddingX;
					g.DrawString("GEX /", labelFont, labelBrush, optCol2X, row2Y + labelOffsetY);
					float gexLabelW = g.MeasureString("GEX /", labelFont).Width + 2f * scale;
					g.DrawString($"{GexIntervalSeconds}s", timeFont, timeBrush, optCol2X + gexLabelW, row2Y + labelOffsetY);
					DrawOptionRatio(gexCell.Item3, hasGexData, hudX + 2f * colWidth);
					using (SolidBrush gexBrush = new SolidBrush(Color.FromArgb(alpha, gexCell.Item2)))
					{
						DrawAutoFitText(g, gexCell.Item1, valueFont, gexBrush, optCol2X - 2f * scale, row2Y + valueOffsetY, maxValueWidth, scale);
					}
					float optCol3X = hudX + 2f * colWidth + cellPaddingX;
					g.DrawString("DEX /", labelFont, labelBrush, optCol3X, row2Y + labelOffsetY);
					float dexLabelW = g.MeasureString("DEX /", labelFont).Width + 2f * scale;
					g.DrawString($"{DexIntervalSeconds}s", timeFont, timeBrush, optCol3X + dexLabelW, row2Y + labelOffsetY);
					DrawOptionRatio(dexCell.Item3, hasDexData, hudX + 3f * colWidth);
					using (SolidBrush dexBrush = new SolidBrush(Color.FromArgb(alpha, dexCell.Item2)))
					{
						DrawAutoFitText(g, dexCell.Item1, valueFont, dexBrush, optCol3X - 2f * scale, row2Y + valueOffsetY, maxValueWidth, scale);
					}
					float optCol4X = hudX + 3f * colWidth + cellPaddingX;
					g.DrawString("VANNA /", labelFont, labelBrush, optCol4X, row2Y + labelOffsetY);
					float vannaLabelW = g.MeasureString("VANNA /", labelFont).Width + 2f * scale;
					g.DrawString($"{VannaIntervalSeconds}s", timeFont, timeBrush, optCol4X + vannaLabelW, row2Y + labelOffsetY);
					DrawOptionRatio(vannaCell.Item3, hasVannaData, hudX + hudWidth);
					using SolidBrush vannaBrush = new SolidBrush(Color.FromArgb(alpha, vannaCell.Item2));
					DrawAutoFitText(g, vannaCell.Item1, valueFont, vannaBrush, optCol4X - 2f * scale, row2Y + valueOffsetY, maxValueWidth, scale);
				}
			}
			// Footer Status Bar
			float footerY = hudY + baseHudHeight;
			float footerTextY = footerY + 2f * scale;
			float footerFontSize = Math.Max(6f, 11f * scale);
			using (Font footerFont = new Font("Segoe UI", footerFontSize, FontStyle.Regular))
			{
				string chartSymbolName = GetActiveSymbol()?.Name;
				if (string.IsNullOrEmpty(chartSymbolName))
				{
					chartSymbolName = _lastKnownSymbolName;
				}
				else
				{
					_lastKnownSymbolName = chartSymbolName;
				}
				string optUnderlying = !string.IsNullOrEmpty(GexUnderlying) ? GexUnderlying : (_instrumentPreset?.Name ?? "SPY");
				string atmText = _currentAtmStrike > 0.0 ? $"ATM {_currentAtmStrike:0.##}" : "ATM --";
				string configText = ShowOptionsRow ? $"{chartSymbolName} → {optUnderlying} · {atmText}" : $"{chartSymbolName} · Tape Only";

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
				else if (topicCount == 0 || !_isChainBaselineEstablished)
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

				using (SolidBrush leftBrush = new SolidBrush(Color.FromArgb(alpha, 160, 165, 175)))
				{
					g.DrawString(configText, footerFont, leftBrush, hudX + 12f * scale, footerTextY);
				}

				bool isConfluenceFlashing = EnableHudAlertFlash && (utcNow - _lastConfluenceAlertUtc).TotalSeconds < 2.5;
				if (isConfluenceFlashing)
				{
					string confluenceText = isBullishOptionsConfluence ? "⚡ CONFLUENCIA ALCISTA ⚡" : "⚡ CONFLUENCIA BAJISTA ⚡";
					Color confluenceColor = isBullishOptionsConfluence ? Color.FromArgb(0, 255, 128) : Color.FromArgb(255, 60, 80);
					using (Font confluenceFont = new Font("Segoe UI", footerFontSize, FontStyle.Bold))
					using (SolidBrush centerBrush = new SolidBrush(Color.FromArgb(alpha, confluenceColor)))
					{
						SizeF centerSize = g.MeasureString(confluenceText, confluenceFont);
						float centerX = hudX + (hudWidth - centerSize.Width) / 2f;
						g.DrawString(confluenceText, confluenceFont, centerBrush, centerX, footerTextY);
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


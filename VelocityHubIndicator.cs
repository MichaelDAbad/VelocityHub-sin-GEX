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

		private RectangleF _hudBounds;
		private bool _isDraggingHud;
		private PointF _dragOffset;
		private PointF _dragStartPos;
		private bool _hasMovedDragging;
		private DateTime _lastHudClickTime = DateTime.MinValue;
		private PointF _lastHudClickPos = PointF.Empty;
		private float? _customHudX;
		private float? _customHudY;
		private bool _floatingHud;
		private bool _floatingHudTopMost = true;
		private Thread _floatingHudThread;
		private FloatingHudForm _floatingForm;
		private volatile bool _isStartingFloatingHud;
		private bool _showHud = true;

		private readonly Queue<Tuple<DateTime, double, double>> _tapeTicksQueue = new Queue<Tuple<DateTime, double, double>>();
		private readonly object _dataLock = new object();
		private DateTime _lastVel1AlertUtc;
		private DateTime _lastVel2AlertUtc;
		private DateTime _lastConfluenceAlertUtc;
		private TosRtdClient _rtdClient;
		private InstrumentPreset _instrumentPreset;
		private string _rtdUnderlyingSymbol;
		private double _currentAtmStrike;
		private bool _isChainSubscribed;
		private readonly List<(string callSym, string putSym)> _subscribedStrikePairs = new List<(string, string)>();
		private System.Timers.Timer _optionsPollTimer;
		private readonly Queue<OptionsMetricSnapshot> _optionsSnapshotsQueue = new Queue<OptionsMetricSnapshot>();
		private OptionsMetricSnapshot _latestOptionsSnapshot = new OptionsMetricSnapshot();

		[InputParameter("1. HUD | Mostrar HUD", 10, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public bool ShowHud
		{
			get => _showHud;
			set
			{
				_showHud = value;
				SyncFloatingHudState();
			}
		}

		[InputParameter("1. HUD | Modo Flotante (Fuera del Gráfico)", 11)]
		public bool FloatingHud
		{
			get => _floatingHud;
			set
			{
				_floatingHud = value;
				SyncFloatingHudState();
			}
		}

		[InputParameter("1. HUD | Flotante Siempre Visible (TopMost)", 12)]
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

		[InputParameter("1. HUD | Mostrar Fila Opciones (GEX/KINETIC)", 15, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public bool ShowOptionsRow { get; set; } = true;

		[InputParameter("1. HUD | Intervalo Delta (s)", 20, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudDeltaInterval { get; set; } = 5;

		[InputParameter("1. HUD | Intervalo Velocity 1 (s)", 30, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudVelocityInterval { get; set; } = 5;

		[InputParameter("1. HUD | Intervalo Velocity 2 (s)", 40, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudVelocityInterval2 { get; set; } = 60;

		[InputParameter("1. HUD | Minutos Promedio Vol (m)", 45, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudAvgVolMinutes { get; set; } = 5;

		[InputParameter("4. Opciones | Símbolo Subyacente", 200, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public string GexUnderlying { get; set; } = "NDX";

		[InputParameter("4. Opciones | Intervalo KINETIC (s)", 201, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int KineticIntervalSeconds { get; set; } = 60;

		[InputParameter("4. Opciones | Intervalo GEX (s)", 202, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int GexIntervalSeconds { get; set; } = 60;

		[InputParameter("4. Opciones | Intervalo DEX (s)", 203, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int DexIntervalSeconds { get; set; } = 60;

		[InputParameter("4. Opciones | Intervalo VANNA (s)", 204, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int VannaIntervalSeconds { get; set; } = 60;

		[InputParameter("2. Alertas | V1: Habilitar", 50, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public bool EnableHudVelocityAlert1 { get; set; }

		[InputParameter("2. Alertas | V1: Umbral de Volumen", 60, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudVelocityAlertThreshold1 { get; set; } = 5000;

		[InputParameter("2. Alertas | V1: Archivo de Sonido (.wav)", 70, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public string HudVelocityAlertCustomSound1 { get; set; } = "";

		[InputParameter("2. Alertas | V2: Habilitar", 80, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public bool EnableHudVelocityAlert2 { get; set; }

		[InputParameter("2. Alertas | V2: Umbral de Volumen", 90, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudVelocityAlertThreshold2 { get; set; } = 15000;

		[InputParameter("2. Alertas | V2: Archivo de Sonido (.wav)", 95, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public string HudVelocityAlertCustomSound2 { get; set; } = "";

		[InputParameter("2. Alertas | Confluencia: Habilitar", 100, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public bool EnableConfluenceAlert { get; set; }

		[InputParameter("2. Alertas | Confluencia: % Mínimo de Flujo", 101, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int ConfluenceThreshold { get; set; } = 80;

		[InputParameter("2. Alertas | Confluencia: Delta Mínimo", 102, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int ConfluenceMinDelta { get; set; } = 200;

		[InputParameter("2. Alertas | Confluencia: Exigir Alto Vol V1", 103, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public bool ConfluenceRequiresVolume { get; set; } = true;

		[InputParameter("2. Alertas | Confluencia: Archivo de Sonido (.wav)", 104, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public string ConfluenceAlertCustomSound { get; set; } = "";

		[InputParameter("3. Visual | Escala", 110, 0.5, 3.0, 0.1, 2, null)]
		public double HudScale { get; set; } = 1.0;

		[InputParameter("3. Visual | Ancho (Px)", 111, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudWidth { get; set; } = 640;

		[InputParameter("3. Visual | Alto (Px)", 112, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudHeight { get; set; } = 150;

		[InputParameter("3. Visual | Margen X (Derecha)", 113, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudMarginX { get; set; } = 150;

		[InputParameter("3. Visual | Margen Y (Abajo)", 114, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public int HudMarginY { get; set; } = 300;

		[InputParameter("3. Visual | Opacidad (0-100)", 115, 0.0, 100.0, 5.0, 2, null)]
		public int HudOpacity { get; set; } = 85;

		[InputParameter("3. Visual | Posición X Manual (-1 = Auto)", 116, -1.0, 10000.0, 1.0, 0, null)]
		public int CustomHudX { get; set; } = -1;

		[InputParameter("3. Visual | Posición Y Manual (-1 = Auto)", 117, -1.0, 10000.0, 1.0, 0, null)]
		public int CustomHudY { get; set; } = -1;

		[InputParameter("3. Visual | Posición X Ventana Flotante (-1 = Auto)", 118, -1.0, 10000.0, 1.0, 0, null)]
		public int FloatingHudX { get; set; } = -1;

		[InputParameter("3. Visual | Posición Y Ventana Flotante (-1 = Auto)", 119, -1.0, 10000.0, 1.0, 0, null)]
		public int FloatingHudY { get; set; } = -1;

		[InputParameter("3. Visual | Fondo Dinámico (Camaleón)", 115, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public bool EnableDynamicBackground { get; set; } = true;

		[InputParameter("3. Visual | Color Fondo Base", 116, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color HudBgColor { get; set; } = Color.FromArgb(220, 12, 14, 18);

		[InputParameter("3. Visual | Color Positivo (Ask)", 117, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color AskColor { get; set; } = Color.FromArgb(190, 0, 150, 255);

		[InputParameter("3. Visual | Color Negativo (Bid)", 118, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color BidColor { get; set; } = Color.FromArgb(190, 255, 50, 50);

		[InputParameter("3. Visual | Color Texto Vol 1", 119, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color Vol1Color { get; set; } = Color.White;

		[InputParameter("3. Visual | Color Texto Vol 2", 120, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color Vol2Color { get; set; } = Color.White;

		[InputParameter("3. Visual | Color Texto Avg Vol", 121, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color AvgVolColor { get; set; } = Color.FromArgb(255, 200, 50);

		[InputParameter("3. Visual | Color Etiquetas (Ej: DELTA)", 122, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color LabelColor { get; set; } = Color.DarkGray;

		[InputParameter("3. Visual | Color Tiempos (Ej: 60s)", 123, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color TimeColor { get; set; } = Color.WhiteSmoke;

		[InputParameter("3. Visual | Color Borde", 124, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color BorderColor { get; set; } = Color.FromArgb(100, 100, 120);

		[InputParameter("3. Visual | Color Separadores", 125, -2147483648.0, 2147483647.0, 0.01, 2, null)]
		public Color SeparatorColor { get; set; } = Color.FromArgb(255, 255, 255);

		public override string ShortName => "Velocity HUB";

		public override IList<SettingItem> Settings
		{
			get
			{
				IList<SettingItem> settings = base.Settings;
				settings.Add(new SettingItemFile("HudVelocityAlertCustomSound1", HudVelocityAlertCustomSound1, "WAV Files (*.wav)|*.wav")
				{
					Text = "2. Alertas | Audio Alerta V1 (.wav)",
					SortIndex = 70
				});
				settings.Add(new SettingItemFile("HudVelocityAlertCustomSound2", HudVelocityAlertCustomSound2, "WAV Files (*.wav)|*.wav")
				{
					Text = "2. Alertas | Audio Alerta V2 (.wav)",
					SortIndex = 100
				});
				settings.Add(new SettingItemFile("ConfluenceAlertCustomSound", ConfluenceAlertCustomSound, "WAV Files (*.wav)|*.wav")
				{
					Text = "2. Alertas | Audio Confluencia (.wav)",
					SortIndex = 105
				});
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
				SyncFloatingHudState();
			}
		}

		public VelocityHubIndicator()
		{
			Name = "Velocity HUB";
			Description = "Monitor de velocidad de cinta en tiempo real con alertas";
		}

		protected override void OnInit()
		{
			if (CustomHudX >= 0) _customHudX = CustomHudX;
			if (CustomHudY >= 0) _customHudY = CustomHudY;

			if (CurrentChart != null)
			{
				CurrentChart.MouseDown += OnChartMouseDown;
				CurrentChart.MouseMove += OnChartMouseMove;
				CurrentChart.MouseUp += OnChartMouseUp;
			}
			if (Symbol != null)
			{
				Symbol.NewLast += OnSymbolNewLast;
			}
			if (CurrentChart != null && FloatingHud && ShowHud)
			{
				StartFloatingHud();
			}
			if (!ShowOptionsRow)
			{
				return;
			}
			try
			{
				_instrumentPreset = InstrumentPreset.GetByName(GexUnderlying);
				_rtdUnderlyingSymbol = _instrumentPreset?.GetRtdUnderlying() ?? GexUnderlying;
				_rtdClient = new TosRtdClient();
				_rtdClient.Start();
				_rtdClient.Subscribe("LAST", _rtdUnderlyingSymbol);
				_rtdClient.Subscribe("MARK", _rtdUnderlyingSymbol);
				_rtdClient.Subscribe("CLOSE", _rtdUnderlyingSymbol);
				_optionsPollTimer = new System.Timers.Timer(500.0);
				_optionsPollTimer.Elapsed += OnOptionsPollTimerElapsed;
				_optionsPollTimer.Start();
			}
			catch
			{
			}
		}

		protected override void OnClear()
		{
			StopFloatingHud();
			FloatingHudForm.CloseAllFormsForIndicator(this);
			if (CurrentChart != null)
			{
				CurrentChart.MouseDown -= OnChartMouseDown;
				CurrentChart.MouseMove -= OnChartMouseMove;
				CurrentChart.MouseUp -= OnChartMouseUp;
			}
			if (Symbol != null)
			{
				Symbol.NewLast -= OnSymbolNewLast;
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
			}
			try
			{
				_rtdClient?.Dispose();
			}
			catch
			{
			}
		}

		private void OnOptionsPollTimerElapsed(object sender, ElapsedEventArgs e)
		{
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
			lock (_dataLock)
			{
				OptionsMetricSnapshot currentSnapshot = new OptionsMetricSnapshot
				{
					TimestampUtc = DateTime.UtcNow,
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
					double kineticTotal = kineticCallSum + kineticPutSum;
					double gexTotal = gexCallSum + gexPutSum;
					double dexTotal = dexCallSum + dexPutSum;
					double vannaTotal = vannaCallSum + vannaPutSum;
					currentSnapshot.KineticEma = 0.1 * kineticTotal + 0.9 * previousSnapshot.KineticEma;
					currentSnapshot.GexEma = 0.1 * gexTotal + 0.9 * previousSnapshot.GexEma;
					currentSnapshot.DexEma = 0.1 * dexTotal + 0.9 * previousSnapshot.DexEma;
					currentSnapshot.VannaEma = 0.1 * vannaTotal + 0.9 * previousSnapshot.VannaEma;
				}
				else
				{
					currentSnapshot.KineticEma = kineticCallSum + kineticPutSum;
					currentSnapshot.GexEma = gexCallSum + gexPutSum;
					currentSnapshot.DexEma = dexCallSum + dexPutSum;
					currentSnapshot.VannaEma = vannaCallSum + vannaPutSum;
				}
				_optionsSnapshotsQueue.Enqueue(currentSnapshot);
				_latestOptionsSnapshot = currentSnapshot;
			}
		}

		private void OnSymbolNewLast(Symbol symbol, Last last)
		{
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
				_tapeTicksQueue.Enqueue(new Tuple<DateTime, double, double>(DateTime.UtcNow, last.Size, signedDelta));
			}
		}

		public override void OnPaintChart(PaintChartEventArgs args)
		{
			base.OnPaintChart(args);
			if (ShowHud)
			{
				if (FloatingHud)
				{
					if (CurrentChart != null && (FloatingHudForm.Current == null || FloatingHudForm.Current.IsDisposed))
					{
						StartFloatingHud();
					}
				}
				else
				{
					Graphics graphics = args.Graphics;
					graphics.SmoothingMode = SmoothingMode.AntiAlias;
					RenderHud(graphics, args.Rectangle);
				}
			}
		}

		public void PaintHudFloating(Graphics g, Rectangle bounds)
		{
			if (ShowHud)
			{
				RenderHud(g, bounds, isFloating: true);
			}
		}

		public void SyncFloatingHudState()
		{
			if (CurrentChart == null)
				return;

			if (_floatingHud && ShowHud)
			{
				StartFloatingHud();
			}
			else
			{
				StopFloatingHud();
			}
		}

		private static readonly object s_FloatingHudGlobalLock = new object();

		private void StartFloatingHud()
		{
			if (CurrentChart == null || !ShowHud || !FloatingHud)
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
							Application.Run(context);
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
				if (latestSnapshot != null)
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
			if (EnableHudVelocityAlert1 && vol1Sum >= (double)HudVelocityAlertThreshold1 && (utcNow - _lastVel1AlertUtc).TotalSeconds > 1.0)
			{
				_lastVel1AlertUtc = utcNow;
				PlayAlertSoundAsync(HudVelocityAlertCustomSound1);
			}
			if (EnableHudVelocityAlert2 && vol2Sum >= (double)HudVelocityAlertThreshold2 && (utcNow - _lastVel2AlertUtc).TotalSeconds > 1.0)
			{
				_lastVel2AlertUtc = utcNow;
				PlayAlertSoundAsync(HudVelocityAlertCustomSound2);
			}
			float bullishThreshold = (float)ConfluenceThreshold / 100f;
			bool isBullishOptionsConfluence = kineticCell.Item3 >= bullishThreshold && gexCell.Item3 >= bullishThreshold && dexCell.Item3 >= bullishThreshold && vannaCell.Item3 >= bullishThreshold;
			float bearishThreshold = 1f - bullishThreshold;
			bool isBearishOptionsConfluence = kineticCell.Item3 <= bearishThreshold && gexCell.Item3 <= bearishThreshold && dexCell.Item3 <= bearishThreshold && vannaCell.Item3 <= bearishThreshold;
			if (EnableConfluenceAlert && (utcNow - _lastConfluenceAlertUtc).TotalSeconds > 1.0)
			{
				bool isBullishSignal = isBullishOptionsConfluence && deltaSum >= (double)ConfluenceMinDelta;
				bool isBearishSignal = isBearishOptionsConfluence && deltaSum <= (double)(-ConfluenceMinDelta);
				if ((isBullishSignal | isBearishSignal) && (!ConfluenceRequiresVolume || vol1Sum >= (double)HudVelocityAlertThreshold1))
				{
					_lastConfluenceAlertUtc = utcNow;
					PlayAlertSoundAsync(ConfluenceAlertCustomSound);
				}
			}
			float scale = (float)HudScale;
			float hudWidth = (float)HudWidth * scale;
			float hudHeight = (ShowOptionsRow ? ((float)HudHeight * scale) : ((float)HudHeight / 2f * scale));
			float rowHeight = (ShowOptionsRow ? (hudHeight / 2f) : hudHeight);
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
				hudX = (float)(chartBounds.Right - HudMarginX) - hudWidth;
				hudY = (float)(chartBounds.Bottom - HudMarginY) - hudHeight;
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
				Color borderColor = _isDraggingHud ? Color.FromArgb(220, 0, 180, 255) : Color.FromArgb((int)(51f * ((float)HudOpacity / 100f)), BorderColor);
				float borderWidth = _isDraggingHud ? 2f : 1f;
				using Pen borderPen = new Pen(borderColor, borderWidth);
				g.DrawPath(borderPen, path);
			}
			float colWidth = hudWidth / 4f;
			using (Pen separatorPen = new Pen(Color.FromArgb((int)(30.599998f * ((float)HudOpacity / 100f)), SeparatorColor), 1f))
			{
				for (int colIdx = 1; colIdx <= 3; colIdx++)
				{
					g.DrawLine(separatorPen, hudX + (float)colIdx * colWidth, hudY + 15f * scale, hudX + (float)colIdx * colWidth, hudY + hudHeight - 25f * scale);
				}
				if (ShowOptionsRow)
				{
					g.DrawLine(separatorPen, hudX + 15f * scale, hudY + rowHeight, hudX + hudWidth - 15f * scale, hudY + rowHeight);
				}
			}
			float heightRatio = rowHeight / (75f * scale);
			using (Font labelFont = new Font("Segoe UI", Math.Max(5f, 9f * scale * heightRatio), FontStyle.Regular))
			{
				using Font timeFont = new Font("Segoe UI", Math.Max(5f, 9f * scale * heightRatio), FontStyle.Bold);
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
				g.DrawString($"{HudDeltaInterval}s", timeFont, timeBrush, col1X + 45f * scale, row1Y + labelOffsetY);
				using (SolidBrush deltaBrush = new SolidBrush(Color.FromArgb(alpha, deltaDirectionColor)))
				{
					string deltaText = ((deltaSum > 0.0) ? "+" : "") + FormatVolumeNumber(deltaSum);
					DrawAutoFitText(g, deltaText, valueFont, deltaBrush, col1X - 2f * scale, row1Y + valueOffsetY, maxValueWidth, scale);
				}
				float col2X = hudX + colWidth + cellPaddingX;
				g.DrawString("VOL /", labelFont, labelBrush, col2X, row1Y + labelOffsetY);
				g.DrawString($"{HudVelocityInterval}s", timeFont, timeBrush, col2X + 35f * scale, row1Y + labelOffsetY);
				using (SolidBrush vol1Brush = new SolidBrush(Color.FromArgb(alpha, Vol1Color)))
				{
					DrawAutoFitText(g, FormatVolumeNumber(vol1Sum), valueFont, vol1Brush, col2X - 2f * scale, row1Y + valueOffsetY, maxValueWidth, scale);
				}
				float col3X = hudX + 2f * colWidth + cellPaddingX;
				g.DrawString("VOL /", labelFont, labelBrush, col3X, row1Y + labelOffsetY);
				g.DrawString($"{HudVelocityInterval2}s", timeFont, timeBrush, col3X + 35f * scale, row1Y + labelOffsetY);
				using (SolidBrush vol2Brush = new SolidBrush(Color.FromArgb(alpha, Vol2Color)))
				{
					DrawAutoFitText(g, FormatVolumeNumber(vol2Sum), valueFont, vol2Brush, col3X - 2f * scale, row1Y + valueOffsetY, maxValueWidth, scale);
				}
				float col4X = hudX + 3f * colWidth + cellPaddingX;
				g.DrawString("VOL /", labelFont, labelBrush, col4X, row1Y + labelOffsetY);
				g.DrawString($"{HudAvgVolMinutes}m", timeFont, timeBrush, col4X + 35f * scale, row1Y + labelOffsetY);
				using (SolidBrush avgVolBrush = new SolidBrush(Color.FromArgb(alpha, AvgVolColor)))
				{
					DrawAutoFitText(g, FormatVolumeNumber(avgVolSum), valueFont, avgVolBrush, col4X - 2f * scale, row1Y + valueOffsetY, maxValueWidth, scale);
				}
				if (ShowOptionsRow)
				{
					float row2Y = hudY + rowHeight;
					float optCol1X = hudX + cellPaddingX;
					g.DrawString("KINETIC /", labelFont, labelBrush, optCol1X, row2Y + labelOffsetY);
					g.DrawString($"{KineticIntervalSeconds}s", timeFont, timeBrush, optCol1X + 55f * scale, row2Y + labelOffsetY);
					using (SolidBrush kineticBrush = new SolidBrush(Color.FromArgb(alpha, kineticCell.Item2)))
					{
						DrawAutoFitText(g, kineticCell.Item1, valueFont, kineticBrush, optCol1X - 2f * scale, row2Y + valueOffsetY, maxValueWidth, scale);
					}
					float optCol2X = hudX + colWidth + cellPaddingX;
					g.DrawString("GEX /", labelFont, labelBrush, optCol2X, row2Y + labelOffsetY);
					g.DrawString($"{GexIntervalSeconds}s", timeFont, timeBrush, optCol2X + 35f * scale, row2Y + labelOffsetY);
					using (SolidBrush gexBrush = new SolidBrush(Color.FromArgb(alpha, gexCell.Item2)))
					{
						DrawAutoFitText(g, gexCell.Item1, valueFont, gexBrush, optCol2X - 2f * scale, row2Y + valueOffsetY, maxValueWidth, scale);
					}
					float optCol3X = hudX + 2f * colWidth + cellPaddingX;
					g.DrawString("DEX /", labelFont, labelBrush, optCol3X, row2Y + labelOffsetY);
					g.DrawString($"{DexIntervalSeconds}s", timeFont, timeBrush, optCol3X + 35f * scale, row2Y + labelOffsetY);
					using (SolidBrush dexBrush = new SolidBrush(Color.FromArgb(alpha, dexCell.Item2)))
					{
						DrawAutoFitText(g, dexCell.Item1, valueFont, dexBrush, optCol3X - 2f * scale, row2Y + valueOffsetY, maxValueWidth, scale);
					}
					float optCol4X = hudX + 3f * colWidth + cellPaddingX;
					g.DrawString("VANNA /", labelFont, labelBrush, optCol4X, row2Y + labelOffsetY);
					g.DrawString($"{VannaIntervalSeconds}s", timeFont, timeBrush, optCol4X + 50f * scale, row2Y + labelOffsetY);
					using SolidBrush vannaBrush = new SolidBrush(Color.FromArgb(alpha, vannaCell.Item2));
					DrawAutoFitText(g, vannaCell.Item1, valueFont, vannaBrush, optCol4X - 2f * scale, row2Y + valueOffsetY, maxValueWidth, scale);
				}
			}
			float bottomBarY = hudY + hudHeight - 12f * scale;
			float bottomBarWidth = hudWidth - 24f * scale;
			RectangleF bottomBarRect = new RectangleF(hudX + 12f * scale, bottomBarY, bottomBarWidth, 4f * scale);
			using GraphicsPath bottomBarPath = CreateRoundedRectPath(bottomBarRect, (int)(2f * scale));
			using SolidBrush bottomBarBrush = new SolidBrush(Color.FromArgb((int)(40f * ((float)HudOpacity / 100f)), deltaDirectionColor));
			g.FillPath(bottomBarBrush, bottomBarPath);
		}

		private void PlayAlertSoundAsync(string soundFilePath)
		{
			if (string.IsNullOrEmpty(soundFilePath) || !File.Exists(soundFilePath))
			{
				return;
			}
			ThreadPool.QueueUserWorkItem(delegate
			{
				try
				{
					using SoundPlayer soundPlayer = new SoundPlayer(soundFilePath);
					soundPlayer.PlaySync();
				}
				catch
				{
				}
			});
		}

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

		private void OnChartMouseDown(object sender, ChartMouseNativeEventArgs e)
		{
			if (!ShowHud || FloatingHud)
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
			if (!ShowHud)
				return;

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
	}
}

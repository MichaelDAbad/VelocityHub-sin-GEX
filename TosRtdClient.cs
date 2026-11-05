using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace VelocityHub
{
	public class TosRtdClient : IDisposable
	{
		private static dynamic _rtdServer;

		private static RtdUpdateSink _updateSink;

		private static Thread _comThread;

		private static volatile bool _isRunning;

		private static volatile bool _isConnected;

		private static int _consecutiveErrors = 0;

		private static DateTime _lastDataReceivedUtc = DateTime.MinValue;

		private static Func<DateTime> _getLastDataUtc;

		private static Func<int> _getTopicCount;

		private static int _nextTopicId = 1;

		private static readonly Dictionary<int, TopicInfo> _topicsById = new Dictionary<int, TopicInfo>();

		private static readonly Dictionary<string, TopicInfo> _topicsByKey = new Dictionary<string, TopicInfo>();

		private static readonly object _globalLock = new object();

		private static ConcurrentDictionary<string, double> _sharedValues;

		private static Dictionary<string, int> _topicRefCounts;

		private static object _crossAppLock = new object();

		private static int _disconnecting;

		private static volatile bool _reconnectRequested;

		private static Action<string, string> _sharedSubscribeAction;

		private static Action<string> _sharedUnsubscribeAction;

		private static Func<bool> _sharedIsConnectedFunc;

		private static Func<string> _sharedStatusFunc;

		private static Func<string> _sharedLastErrorFunc;

		private static Func<int> _sharedLoopCountFunc;

		private static Func<string> _sharedSubscribeLogFunc;

		private static bool _isCrossAppDomainEngine = false;

		private static string _statusMessage = "Disconnected";

		private static string _lastErrorMessage = "";

		private static string _subscribeLog = "";

		private static int _loopCount = 0;

		private static readonly ConcurrentQueue<(string symbol, string quoteType)> _subscribeQueue = new ConcurrentQueue<(string, string)>();

		private static readonly ConcurrentQueue<string> _unsubscribeQueue = new ConcurrentQueue<string>();

		private static int _activeClientInstances = 0;

		private static System.Threading.Timer _idleGraceTimer;

		private readonly HashSet<string> _clientSubscribedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		private bool _isDisposed;

		public ConcurrentDictionary<string, double> Values => _sharedValues;

		public bool IsConnected => _sharedIsConnectedFunc?.Invoke() ?? false;

		public string Status => _sharedStatusFunc?.Invoke() ?? "Uninitialized";

		public string LastError => _sharedLastErrorFunc?.Invoke() ?? "";

		public DateTime LastDataReceivedUtc => _getLastDataUtc?.Invoke() ?? _lastDataReceivedUtc;

		public double SecondsSinceLastData
		{
			get
			{
				DateTime last = LastDataReceivedUtc;
				if (last == DateTime.MinValue)
				{
					return -1.0;
				}
				return (DateTime.UtcNow - last).TotalSeconds;
			}
		}

		public int TopicCount
		{
			get
			{
				if (_getTopicCount != null)
				{
					try
					{
						int count = _getTopicCount();
						if (count > 0)
						{
							return count;
						}
					}
					catch
					{
					}
				}
				lock (_globalLock)
				{
					if (_topicsById.Count > 0)
					{
						return _topicsById.Count;
					}
				}
				if (_crossAppLock != null && _topicRefCounts != null)
				{
					lock (_crossAppLock)
					{
						int activeCount = 0;
						foreach (var kvp in _topicRefCounts)
						{
							if (kvp.Value > 0)
							{
								activeCount++;
							}
						}
						if (activeCount > 0)
						{
							return activeCount;
						}
					}
				}
				if (_sharedValues != null && _sharedValues.Count > 0)
				{
					return _sharedValues.Count;
				}
				return _clientSubscribedKeys.Count;
			}
		}

		public int PendingCount => _subscribeQueue.Count;

		public int LoopCount
		{
			get
			{
				return _sharedLoopCountFunc?.Invoke() ?? 0;
			}
			set
			{
			}
		}

		public string SubscribeLog => _sharedSubscribeLogFunc?.Invoke() ?? "";

		public TosRtdClient()
		{
			lock (_globalLock)
			{
				if (_idleGraceTimer != null)
				{
					_idleGraceTimer.Dispose();
					_idleGraceTimer = null;
				}
				_activeClientInstances++;
			}
		}

		private static bool IsSharedEngineCompatible(Dictionary<string, object> d)
		{
			// SPEC-013: un motor publicado por otra versión/indicador puede carecer de claves o tipos.
			try
			{
				return d.TryGetValue("Values", out var v) && v is ConcurrentDictionary<string, double>
					&& d.TryGetValue("RefCounts", out var r) && r is Dictionary<string, int>
					&& d.TryGetValue("LockObj", out var l) && l != null
					&& d.TryGetValue("Subscribe", out var s) && s is Action<string, string>
					&& d.TryGetValue("UnsubscribeKey", out var u) && u is Action<string>
					&& d.TryGetValue("IsConnected", out var c) && c is Func<bool>
					&& d.TryGetValue("Status", out var st) && st is Func<string>
					&& d.TryGetValue("LastError", out var le) && le is Func<string>
					&& d.TryGetValue("LoopCount", out var lc) && lc is Func<int>
					&& d.TryGetValue("SubscribeLog", out var sl) && sl is Func<string>;
			}
			catch
			{
				return false;
			}
		}

		public void Start()
		{
			lock (_globalLock)
			{
				if (_isRunning)
				{
					return;
				}
				if (AppDomain.CurrentDomain.GetData("TOS_RTD_ENGINE_DICT") is Dictionary<string, object> sharedEngineDict
					&& IsSharedEngineCompatible(sharedEngineDict))
				{
					Thread engineThread = sharedEngineDict.TryGetValue("ComThread", out var ct) ? ct as Thread : null;
					if (engineThread != null && !engineThread.IsAlive)
					{
						AppDomain.CurrentDomain.SetData("TOS_RTD_ENGINE_DICT", null);
					}
					else
					{
						_sharedValues = (ConcurrentDictionary<string, double>)sharedEngineDict["Values"];
						_topicRefCounts = (Dictionary<string, int>)sharedEngineDict["RefCounts"];
						_crossAppLock = sharedEngineDict["LockObj"];
						_sharedSubscribeAction = (Action<string, string>)sharedEngineDict["Subscribe"];
						_sharedUnsubscribeAction = (Action<string>)sharedEngineDict["UnsubscribeKey"];
						_sharedIsConnectedFunc = (Func<bool>)sharedEngineDict["IsConnected"];
						_sharedStatusFunc = (Func<string>)sharedEngineDict["Status"];
						_sharedLastErrorFunc = (Func<string>)sharedEngineDict["LastError"];
						_sharedLoopCountFunc = (Func<int>)sharedEngineDict["LoopCount"];
						_sharedSubscribeLogFunc = (Func<string>)sharedEngineDict["SubscribeLog"];
						if (sharedEngineDict.ContainsKey("GetLastDataUtc"))
						{
							_getLastDataUtc = (Func<DateTime>)sharedEngineDict["GetLastDataUtc"];
						}
						if (sharedEngineDict.ContainsKey("GetTopicCount"))
						{
							_getTopicCount = (Func<int>)sharedEngineDict["GetTopicCount"];
						}
						else
						{
							_getTopicCount = () =>
							{
								if (_topicRefCounts != null)
								{
									lock (_crossAppLock)
									{
										int active = 0;
										foreach (var kvp in _topicRefCounts)
										{
											if (kvp.Value > 0)
											{
												active++;
											}
										}
										if (active > 0)
										{
											return active;
										}
									}
								}
								return _sharedValues?.Count ?? 0;
							};
							try
							{
								sharedEngineDict["GetTopicCount"] = _getTopicCount;
							}
							catch
							{
							}
						}
						_isRunning = true;
						_isCrossAppDomainEngine = false;
						_statusMessage = "Connected to Shared AppDomain Engine";
						return;
					}
				}

				_sharedValues = new ConcurrentDictionary<string, double>(StringComparer.OrdinalIgnoreCase);
				_topicRefCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
				_crossAppLock = new object();
				_isCrossAppDomainEngine = true;

				_sharedSubscribeAction = delegate (string quoteType, string symbol)
				{
					lock (_crossAppLock)
					{
						string key = symbol + ":" + quoteType;
						bool needsSub;
						lock (_globalLock)
						{
							needsSub = !_topicsByKey.ContainsKey(key);
						}
						if (needsSub)
						{
							_subscribeQueue.Enqueue((symbol, quoteType));
						}
					}
				};

				_sharedUnsubscribeAction = delegate (string key)
				{
					lock (_crossAppLock)
					{
						_unsubscribeQueue.Enqueue(key);
					}
				};

				_sharedIsConnectedFunc = () => _isConnected;
				_sharedStatusFunc = () => _statusMessage;
				_sharedLastErrorFunc = () => _lastErrorMessage;
				_sharedLoopCountFunc = () => _loopCount;
				_sharedSubscribeLogFunc = () => _subscribeLog;
				_getLastDataUtc = () => _lastDataReceivedUtc;
				_getTopicCount = () =>
				{
					lock (_globalLock)
					{
						if (_topicsById.Count > 0)
						{
							return _topicsById.Count;
						}
					}
					if (_topicRefCounts != null)
					{
						lock (_crossAppLock)
						{
							int active = 0;
							foreach (var kvp in _topicRefCounts)
							{
								if (kvp.Value > 0)
								{
									active++;
								}
							}
							return active;
						}
					}
					return 0;
				};

				_comThread = new Thread(ComThreadLoop)
				{
					Name = "TOS_RTD_SHARED_COM",
					IsBackground = true
				};
				_comThread.SetApartmentState(ApartmentState.STA);

				Dictionary<string, object> sharedEngineData = new Dictionary<string, object>
				{
					{ "Values", _sharedValues },
					{ "RefCounts", _topicRefCounts },
					{ "LockObj", _crossAppLock },
					{ "Subscribe", _sharedSubscribeAction },
					{ "UnsubscribeKey", _sharedUnsubscribeAction },
					{ "IsConnected", _sharedIsConnectedFunc },
					{ "Status", _sharedStatusFunc },
					{ "LastError", _sharedLastErrorFunc },
					{ "LoopCount", _sharedLoopCountFunc },
					{ "SubscribeLog", _sharedSubscribeLogFunc },
					{ "GetLastDataUtc", _getLastDataUtc },
					{ "GetTopicCount", _getTopicCount },
					{ "ComThread", _comThread }
				};
				AppDomain.CurrentDomain.SetData("TOS_RTD_ENGINE_DICT", sharedEngineData);
				_isRunning = true;
				_statusMessage = "Initializing COM...";
				_comThread.Start();
			}
		}

		public void Stop()
		{
			ClearAll();
		}

		public void Subscribe(string quoteType, string symbol)
		{
			if (string.IsNullOrEmpty(symbol) || string.IsNullOrEmpty(quoteType))
			{
				return;
			}
			string topicKey = symbol + ":" + quoteType;
			lock (_crossAppLock)
			{
				if (!_clientSubscribedKeys.Add(topicKey))
				{
					return;
				}
				if (_topicRefCounts.TryGetValue(topicKey, out var currentRefCount))
				{
					_topicRefCounts[topicKey] = Math.Max(1, currentRefCount + 1);
				}
				else
				{
					_topicRefCounts[topicKey] = 1;
				}

				if (_isCrossAppDomainEngine)
				{
					bool needsSub;
					lock (_globalLock)
					{
						needsSub = !_topicsByKey.ContainsKey(topicKey);
					}
					if (needsSub)
					{
						_subscribeQueue.Enqueue((symbol, quoteType));
					}
				}
				else
				{
					_sharedSubscribeAction?.Invoke(quoteType, symbol);
				}
			}
		}

		public void Unsubscribe(string quoteType, string symbol)
		{
			if (string.IsNullOrEmpty(symbol) || string.IsNullOrEmpty(quoteType))
			{
				return;
			}
			string topicKey = symbol + ":" + quoteType;
			lock (_crossAppLock)
			{
				if (!_clientSubscribedKeys.Remove(topicKey))
				{
					return;
				}
				if (!_topicRefCounts.TryGetValue(topicKey, out var currentRefCount))
				{
					return;
				}
				if (currentRefCount <= 1)
				{
					_topicRefCounts[topicKey] = 0;
					string closureKey = topicKey;
					Task.Run(async delegate
					{
						await Task.Delay(5000);
						lock (_crossAppLock)
						{
							if (_topicRefCounts.TryGetValue(closureKey, out int activeRefs) && activeRefs > 0)
							{
								return;
							}
							_topicRefCounts.Remove(closureKey);
							if (_isCrossAppDomainEngine)
							{
								_unsubscribeQueue.Enqueue(closureKey);
							}
							else
							{
								_sharedUnsubscribeAction?.Invoke(closureKey);
							}
						}
					});
				}
				else
				{
					_topicRefCounts[topicKey] = currentRefCount - 1;
				}
			}
		}

		public void UnsubscribePrefix(string prefix)
		{
			if (string.IsNullOrEmpty(prefix))
			{
				return;
			}
			List<string> keysToRemove = new List<string>();
			lock (_crossAppLock)
			{
				foreach (string mySubscription in _clientSubscribedKeys)
				{
					if (mySubscription.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
					{
						keysToRemove.Add(mySubscription);
					}
				}
				foreach (string topicKey in keysToRemove)
				{
					_clientSubscribedKeys.Remove(topicKey);
					if (!_topicRefCounts.TryGetValue(topicKey, out var currentRefCount))
					{
						continue;
					}
					if (currentRefCount <= 1)
					{
						_topicRefCounts[topicKey] = 0;
						string closureKey = topicKey;
						Task.Run(async delegate
						{
							await Task.Delay(5000);
							lock (_crossAppLock)
							{
								if (_topicRefCounts.TryGetValue(closureKey, out int activeRefs) && activeRefs > 0)
								{
									return;
								}
								_topicRefCounts.Remove(closureKey);
								if (_isCrossAppDomainEngine)
								{
									_unsubscribeQueue.Enqueue(closureKey);
								}
								else
								{
									_sharedUnsubscribeAction?.Invoke(closureKey);
								}
							}
						});
					}
					else
					{
						_topicRefCounts[topicKey] = currentRefCount - 1;
					}
				}
			}
		}

		public void ClearAll()
		{
			List<string> keysToRemove = new List<string>();
			lock (_crossAppLock)
			{
				keysToRemove.AddRange(_clientSubscribedKeys);
				foreach (string topicKey in keysToRemove)
				{
					_clientSubscribedKeys.Remove(topicKey);
					if (!_topicRefCounts.TryGetValue(topicKey, out var currentRefCount))
					{
						continue;
					}
					if (currentRefCount <= 1)
					{
						_topicRefCounts[topicKey] = 0;
						string closureKey = topicKey;
						Task.Run(async delegate
						{
							await Task.Delay(5000);
							lock (_crossAppLock)
							{
								if (_topicRefCounts.TryGetValue(closureKey, out int activeRefs) && activeRefs > 0)
								{
									return;
								}
								_topicRefCounts.Remove(closureKey);
								if (_isCrossAppDomainEngine)
								{
									_unsubscribeQueue.Enqueue(closureKey);
								}
								else
								{
									_sharedUnsubscribeAction?.Invoke(closureKey);
								}
							}
						});
					}
					else
					{
						_topicRefCounts[topicKey] = currentRefCount - 1;
					}
				}
			}
		}

		private static void ComThreadLoop()
		{
			DateTime lastHeartbeatUtc = DateTime.UtcNow;

			while (_isRunning)
			{
				if (_reconnectRequested)
				{
					_reconnectRequested = false;
					HandleDisconnect("TOS notified Disconnect");
				}
				if (!_isConnected || _rtdServer == null)
				{
					if (!TryConnectServer())
					{
						Thread.Sleep(2000);
						continue;
					}
				}

				_loopCount++;
				try
				{
					Application.DoEvents();
					for (int i = 0; i < 100; i++)
					{
						if (!_unsubscribeQueue.TryDequeue(out var unsubKey))
						{
							break;
						}
						UnsubscribeTopicInternal(unsubKey);
					}
					for (int j = 0; j < 100; j++)
					{
						if (!_subscribeQueue.TryDequeue(out (string symbol, string quoteType) subRequest))
						{
							break;
						}
						SubscribeTopicInternal(subRequest.quoteType, subRequest.symbol);
					}
					_updateSink.HasUpdate = false;
					RefreshRtdTopics();

					if (_isConnected && _rtdServer != null && (DateTime.UtcNow - lastHeartbeatUtc).TotalSeconds >= 3.0)
					{
						lastHeartbeatUtc = DateTime.UtcNow;
						CheckHeartbeat();

						// Watchdog de reconexión tras fallo de internet:
						// Si hay tópicos suscritos pero no se reciben datos desde hace más de 30s,
						// forzar ciclo de reconexión COM para reactivar el streaming interno de ThinkOrSwim.
						if (_topicsById.Count > 0 && _lastDataReceivedUtc != DateTime.MinValue && (DateTime.UtcNow - _lastDataReceivedUtc).TotalSeconds > 30.0)
						{
							HandleDisconnect("Data stalled for > 30s (Internet reconnect recovery)");
						}
					}
				}
				catch (Exception ex)
				{
					_lastErrorMessage = "Loop error: " + ex.Message;
				}
				Thread.Sleep(100);
			}

			DoCleanup();
		}

		private static bool TryConnectServer()
		{
			try
			{
				_statusMessage = "Connecting to TOS RTD...";
				Type typeFromProgID = Type.GetTypeFromProgID("Tos.RTD");
				if (typeFromProgID == null)
				{
					_statusMessage = "ERROR: Tos.RTD not registered";
					_lastErrorMessage = "Tos.RTD COM class not found. Is ThinkOrSwim running?";
					return false;
				}

				_rtdServer = Activator.CreateInstance(typeFromProgID);
				if (_rtdServer == null)
				{
					_statusMessage = "ERROR: Could not create Tos.RTD";
					_lastErrorMessage = "Activator.CreateInstance returned null";
					return false;
				}

				_updateSink = new RtdUpdateSink();
				_updateSink.OnDisconnectAction = OnSinkDisconnected;

				int serverStartResult = 0;
				try
				{
					dynamic rawStartResult = _rtdServer.ServerStart(_updateSink);
					try
					{
						serverStartResult = Convert.ToInt32(rawStartResult);
					}
					catch
					{
						serverStartResult = ((rawStartResult != null) ? 1 : 0);
					}
				}
				catch (Exception ex)
				{
					_statusMessage = "ERROR: ServerStart failed";
					_lastErrorMessage = "ServerStart exception: " + ex.Message;
					CleanUpServerObject();
					return false;
				}

				if (serverStartResult < 0)
				{
					_statusMessage = $"ERROR: ServerStart={serverStartResult}";
					_lastErrorMessage = $"ServerStart returned {serverStartResult}";
					CleanUpServerObject();
					return false;
				}

				_isConnected = true;
				_consecutiveErrors = 0;
				_lastDataReceivedUtc = DateTime.UtcNow;
				_statusMessage = "Connected to TOS RTD ✓";
				_lastErrorMessage = "";

				RequeueAllActiveSubscriptions();
				return true;
			}
			catch (Exception ex)
			{
				_statusMessage = "Connect failed: " + ex.Message;
				_lastErrorMessage = ex.Message;
				CleanUpServerObject();
				return false;
			}
		}

		private static void RequeueAllActiveSubscriptions()
		{
			lock (_globalLock)
			{
				_topicsById.Clear();
				_topicsByKey.Clear();
			}
			lock (_crossAppLock)
			{
				if (_topicRefCounts != null)
				{
					foreach (var kvp in _topicRefCounts)
					{
						if (kvp.Value > 0)
						{
							string key = kvp.Key;
							int idx = key.IndexOf(':');
							if (idx > 0)
							{
								string sym = key.Substring(0, idx);
								string quote = key.Substring(idx + 1);
								_subscribeQueue.Enqueue((sym, quote));
							}
						}
					}
				}
			}
		}

		private static void OnSinkDisconnected()
		{
			// SPEC-013: NO limpiar aquí. Este callback puede dispararse de forma síncrona
			// dentro de ServerTerminate(); solo se solicita la reconexión al hilo COM.
			_reconnectRequested = true;
		}

		private static void HandleDisconnect(string reason)
		{
			if (!_isConnected && _rtdServer == null)
			{
				return;
			}
			_isConnected = false;
			_statusMessage = "Disconnected: " + reason;
			_lastErrorMessage = reason;
			CleanUpServerObject();
		}

		private static void CleanUpServerObject()
		{
			// SPEC-013: guarda de reentrada atómica contra recursión Disconnect -> ServerTerminate.
			if (Interlocked.CompareExchange(ref _disconnecting, 1, 0) != 0)
			{
				return;
			}
			try
			{
				dynamic server = _rtdServer;
				RtdUpdateSink sink = _updateSink;
				_rtdServer = null;
				_isConnected = false;
				if (sink != null)
				{
					sink.OnDisconnectAction = null;
				}
				if (server != null)
				{
					try
					{
						server.ServerTerminate();
					}
					catch
					{
					}
					try
					{
						Marshal.ReleaseComObject(server);
					}
					catch
					{
					}
				}
			}
			catch
			{
			}
			finally
			{
				Interlocked.Exchange(ref _disconnecting, 0);
			}
		}

		private static void CheckHeartbeat()
		{
			if (_rtdServer == null || !_isConnected)
			{
				return;
			}
			try
			{
				int hb = _rtdServer.Heartbeat();
				if (hb <= 0)
				{
					HandleDisconnect("Heartbeat returned inactive");
				}
			}
			catch (COMException comEx)
			{
				HandleDisconnect("TOS RPC Heartbeat failed: " + comEx.Message);
			}
			catch (Exception ex)
			{
				string msg = ex.Message ?? "";
				if (msg.IndexOf("RPC", StringComparison.OrdinalIgnoreCase) >= 0 ||
					msg.IndexOf("disconnected", StringComparison.OrdinalIgnoreCase) >= 0)
				{
					HandleDisconnect("TOS RPC Heartbeat failed: " + msg);
				}
			}
		}

		private static void SubscribeTopicInternal(string quoteType, string symbol)
		{
			if (_rtdServer == null || !_isConnected)
			{
				return;
			}
			string topicKey = symbol + ":" + quoteType;
			lock (_globalLock)
			{
				if (_topicsByKey.ContainsKey(topicKey))
				{
					return;
				}
			}
			int topicId = -1;
			lock (_globalLock)
			{
				int candidateId;
				do
				{
					candidateId = _nextTopicId;
					_nextTopicId++;
					if (_nextTopicId > 190000)
					{
						_nextTopicId = 1;
					}
				}
				while (_topicsById.ContainsKey(candidateId));
				topicId = candidateId;
			}
			dynamic initialRawValue = null;
			string connectError = null;
			try
			{
				object[] connectArgs = new object[2] { quoteType, symbol };
				bool getNewValues = true;
				initialRawValue = _rtdServer.ConnectData(topicId, ref connectArgs, ref getNewValues);
			}
			catch (Exception ex1)
			{
				connectError = "A1:" + ex1.Message;
				try
				{
					object[] connectArgsByVal = new object[2] { quoteType, symbol };
					bool getNewValuesByVal = true;
					initialRawValue = _rtdServer.ConnectData(topicId, connectArgsByVal, getNewValuesByVal);
					connectError = null;
				}
				catch (Exception ex2)
				{
					connectError = "A1:" + ex1.Message + " | A2:" + ex2.Message;
					try
					{
						Array connectArgsArray = new string[2] { quoteType, symbol };
						bool getNewValuesArray = true;
						initialRawValue = _rtdServer.ConnectData(topicId, ref connectArgsArray, ref getNewValuesArray);
						connectError = null;
					}
					catch (Exception ex3)
					{
						connectError = "All ConnectData failed: " + ex3.Message;
					}
				}
			}
			if (connectError != null)
			{
				_lastErrorMessage = "Sub " + topicKey + ": " + connectError;
				if (connectError.IndexOf("0x800706BA", StringComparison.OrdinalIgnoreCase) >= 0 ||
					connectError.IndexOf("0x80010108", StringComparison.OrdinalIgnoreCase) >= 0 ||
					connectError.IndexOf("RPC server is unavailable", StringComparison.OrdinalIgnoreCase) >= 0)
				{
					HandleDisconnect("ConnectData RPC failure: " + connectError);
				}
				return;
			}
			TopicInfo topicInfo = new TopicInfo
			{
				TopicId = topicId,
				Symbol = symbol,
				QuoteType = quoteType,
				Value = 0.0,
				LastUpdate = DateTime.UtcNow
			};
			if (initialRawValue != null)
			{
				try
				{
					topicInfo.Value = Convert.ToDouble(initialRawValue);
				}
				catch
				{
				}
				_sharedValues[topicKey] = topicInfo.Value;
			}
			lock (_globalLock)
			{
				_topicsById[topicId] = topicInfo;
				_topicsByKey[topicKey] = topicInfo;
			}
			_statusMessage = $"Connected — {_topicsById.Count} topics";
			_subscribeLog = _subscribeLog + "OK:" + topicKey + " ";
		}

		private static void UnsubscribeTopicInternal(string key)
		{
			if (_rtdServer == null || !_isConnected)
			{
				return;
			}
			int topicId = -1;
			lock (_globalLock)
			{
				if (_topicRefCounts.ContainsKey(key))
				{
					return;
				}
				if (_topicsByKey.TryGetValue(key, out var topicInfo))
				{
					topicId = topicInfo.TopicId;
				}
			}
			if (topicId != -1)
			{
				try
				{
					_rtdServer.DisconnectData(topicId);
				}
				catch
				{
				}
				lock (_globalLock)
				{
					_topicsByKey.Remove(key);
					_topicsById.Remove(topicId);
					_sharedValues.TryRemove(key, out var _);
				}
			}
			lock (_globalLock)
			{
				_statusMessage = ((_topicsById.Count > 0) ? $"Connected — {_topicsById.Count} topics" : "Connected ✓");
			}
		}

		private static void RefreshRtdTopics()
		{
			if (_rtdServer == null || !_isConnected)
			{
				return;
			}
			try
			{
				int topicCount = 0;
				dynamic rawData = _rtdServer.RefreshData(ref topicCount);
				_consecutiveErrors = 0;
				if (rawData == null || topicCount == 0)
				{
					return;
				}

				_lastDataReceivedUtc = DateTime.UtcNow;

				if (!(rawData is object[,] dataMatrix))
				{
					try
					{
						Array genericMatrix = (Array)rawData;
						if (genericMatrix.Rank == 2)
						{
							int columnCount = genericMatrix.GetLength(1);
							for (int i = 0; i < columnCount; i++)
							{
								try
								{
									int topicId = Convert.ToInt32(genericMatrix.GetValue(0, i));
									object rawVal = genericMatrix.GetValue(1, i);
									UpdateTopic(topicId, rawVal);
								}
								catch
								{
								}
							}
						}
						return;
					}
					catch
					{
						return;
					}
				}
				for (int j = 0; j < topicCount; j++)
				{
					try
					{
						int topicId = Convert.ToInt32(dataMatrix[0, j]);
						object rawVal = dataMatrix[1, j];
						UpdateTopic(topicId, rawVal);
					}
					catch
					{
					}
				}
			}
			catch (Exception ex)
			{
				_consecutiveErrors++;
				string msg = ex.Message ?? "";
				bool isRpcOrCom = ex is COMException ||
								 msg.IndexOf("RPC", StringComparison.OrdinalIgnoreCase) >= 0 ||
								 msg.IndexOf("disconnected", StringComparison.OrdinalIgnoreCase) >= 0 ||
								 msg.IndexOf("0x800706BA", StringComparison.OrdinalIgnoreCase) >= 0 ||
								 msg.IndexOf("0x80010108", StringComparison.OrdinalIgnoreCase) >= 0;

				if (isRpcOrCom || _consecutiveErrors >= 3)
				{
					HandleDisconnect($"TOS connection lost ({ex.GetType().Name}): {msg}");
				}
				else
				{
					_lastErrorMessage = "Refresh: " + msg;
				}
			}
		}

		private static void UpdateTopic(int topicId, object rawVal)
		{
			lock (_globalLock)
			{
				if (!_topicsById.TryGetValue(topicId, out var topicInfo))
				{
					return;
				}
				double parsedValue = 0.0;
				if (rawVal != null)
				{
					try
					{
						parsedValue = Convert.ToDouble(rawVal);
					}
					catch
					{
					}
				}
				topicInfo.Value = parsedValue;
				topicInfo.LastUpdate = DateTime.UtcNow;
				string key = topicInfo.Symbol + ":" + topicInfo.QuoteType;
				_sharedValues[key] = parsedValue;
			}
		}

		private static void DoCleanup()
		{
			_isConnected = false;
			CleanUpServerObject();
			_statusMessage = "Disconnected";
		}

		private static void OnIdleGraceTimerElapsed(object state)
		{
			lock (_globalLock)
			{
				if (_idleGraceTimer != null)
				{
					_idleGraceTimer.Dispose();
					_idleGraceTimer = null;
				}
				_statusMessage = "Idle (COM Thread alive)";
			}
		}

		public void Dispose()
		{
			if (_isDisposed)
			{
				return;
			}
			_isDisposed = true;
			ClearAll();
			lock (_globalLock)
			{
				_activeClientInstances--;
				if (_activeClientInstances <= 0)
				{
					_activeClientInstances = 0;
					if (_idleGraceTimer == null)
					{
						_idleGraceTimer = new System.Threading.Timer(OnIdleGraceTimerElapsed, null, 5000, -1);
					}
				}
			}
			GC.SuppressFinalize(this);
		}
	}
}

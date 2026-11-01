using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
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

		private static int _nextTopicId = 1;

		private static readonly Dictionary<int, TopicInfo> _topicsById = new Dictionary<int, TopicInfo>();

		private static readonly Dictionary<string, TopicInfo> _topicsByKey = new Dictionary<string, TopicInfo>();

		private static readonly object _engineStateLock = new object();

		private static ConcurrentDictionary<string, double> _sharedValues;

		private static Dictionary<string, int> _topicRefCounts;

		private static object _sharedSubscriptionLock;

		private static Action<string, string> _sharedSubscribeAction;

		private static Action<string> _sharedUnsubscribeAction;

		private static Func<bool> _sharedIsConnectedFunc;

		private static Func<string> _sharedStatusFunc;

		private static Func<string> _sharedLastErrorFunc;

		private static Func<int> _sharedLoopCountFunc;

		private static Func<string> _sharedSubscribeLogFunc;

		private static bool _isEngineOwner = false;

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

		public int TopicCount
		{
			get
			{
				lock (_engineStateLock)
				{
					return _topicsById.Count;
				}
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
			lock (_engineStateLock)
			{
				if (_idleGraceTimer != null)
				{
					_idleGraceTimer.Dispose();
					_idleGraceTimer = null;
				}
				_activeClientInstances++;
			}
		}

		public void Start()
		{
			lock (_engineStateLock)
			{
				if (_isRunning)
				{
					return;
				}
				if (AppDomain.CurrentDomain.GetData("TOS_RTD_ENGINE_DICT") is Dictionary<string, object> sharedEngineDict)
				{
					_sharedValues = (ConcurrentDictionary<string, double>)sharedEngineDict["Values"];
					_topicRefCounts = (Dictionary<string, int>)sharedEngineDict["RefCounts"];
					_sharedSubscriptionLock = sharedEngineDict["LockObj"];
					_sharedSubscribeAction = (Action<string, string>)sharedEngineDict["Subscribe"];
					_sharedUnsubscribeAction = (Action<string>)sharedEngineDict["UnsubscribeKey"];
					_sharedIsConnectedFunc = (Func<bool>)sharedEngineDict["IsConnected"];
					_sharedStatusFunc = (Func<string>)sharedEngineDict["Status"];
					_sharedLastErrorFunc = (Func<string>)sharedEngineDict["LastError"];
					_sharedLoopCountFunc = (Func<int>)sharedEngineDict["LoopCount"];
					_sharedSubscribeLogFunc = (Func<string>)sharedEngineDict["SubscribeLog"];
					_isRunning = true;
					_isEngineOwner = false;
					_statusMessage = "Connected to Shared AppDomain Engine";
					return;
				}
				_sharedValues = new ConcurrentDictionary<string, double>(StringComparer.OrdinalIgnoreCase);
				_topicRefCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
				_sharedSubscriptionLock = new object();
				_isEngineOwner = true;
				_sharedSubscribeAction = (string quoteType, string symbol) =>
				{
					lock (_sharedSubscriptionLock)
					{
						_subscribeQueue.Enqueue((symbol, quoteType));
					}
				};
				_sharedUnsubscribeAction = (string topicKey) =>
				{
					lock (_sharedSubscriptionLock)
					{
						_unsubscribeQueue.Enqueue(topicKey);
					}
				};
				_sharedIsConnectedFunc = () => _isConnected;
				_sharedStatusFunc = () => _statusMessage;
				_sharedLastErrorFunc = () => _lastErrorMessage;
				_sharedLoopCountFunc = () => _loopCount;
				_sharedSubscribeLogFunc = () => _subscribeLog;
				Dictionary<string, object> engineData = new Dictionary<string, object>
				{
					{ "Values", _sharedValues },
					{ "RefCounts", _topicRefCounts },
					{ "LockObj", _sharedSubscriptionLock },
					{ "Subscribe", _sharedSubscribeAction },
					{ "UnsubscribeKey", _sharedUnsubscribeAction },
					{ "IsConnected", _sharedIsConnectedFunc },
					{ "Status", _sharedStatusFunc },
					{ "LastError", _sharedLastErrorFunc },
					{ "LoopCount", _sharedLoopCountFunc },
					{ "SubscribeLog", _sharedSubscribeLogFunc }
				};
				AppDomain.CurrentDomain.SetData("TOS_RTD_ENGINE_DICT", engineData);
				_isRunning = true;
				_statusMessage = "Initializing COM...";
				_comThread = new Thread(ComThreadLoop)
				{
					Name = "TOS_RTD_SHARED_COM",
					IsBackground = true
				};
				_comThread.SetApartmentState(ApartmentState.STA);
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
			lock (_sharedSubscriptionLock)
			{
				if (!_clientSubscribedKeys.Add(topicKey))
				{
					return;
				}
				if (_topicRefCounts.TryGetValue(topicKey, out var refCount))
				{
					_topicRefCounts[topicKey] = refCount + 1;
					return;
				}
				_topicRefCounts[topicKey] = 1;
				if (_isEngineOwner)
				{
					_subscribeQueue.Enqueue((symbol, quoteType));
				}
				else
				{
					_sharedSubscribeAction?.Invoke(quoteType, symbol);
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
			lock (_sharedSubscriptionLock)
			{
				foreach (string subscribedKey in _clientSubscribedKeys)
				{
					if (subscribedKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
					{
						keysToRemove.Add(subscribedKey);
					}
				}
				foreach (string topicKey in keysToRemove)
				{
					_clientSubscribedKeys.Remove(topicKey);
					if (!_topicRefCounts.TryGetValue(topicKey, out var refCount))
					{
						continue;
					}
					if (refCount <= 1)
					{
						_topicRefCounts.Remove(topicKey);
						if (_isEngineOwner)
						{
							_unsubscribeQueue.Enqueue(topicKey);
						}
						else
						{
							_sharedUnsubscribeAction?.Invoke(topicKey);
						}
					}
					else
					{
						_topicRefCounts[topicKey] = refCount - 1;
					}
				}
			}
		}

		public void ClearAll()
		{
			List<string> keysToRemove = new List<string>();
			lock (_sharedSubscriptionLock)
			{
				keysToRemove.AddRange(_clientSubscribedKeys);
				foreach (string topicKey in keysToRemove)
				{
					_clientSubscribedKeys.Remove(topicKey);
					if (!_topicRefCounts.TryGetValue(topicKey, out var refCount))
					{
						continue;
					}
					if (refCount <= 1)
					{
						_topicRefCounts.Remove(topicKey);
						if (_isEngineOwner)
						{
							_unsubscribeQueue.Enqueue(topicKey);
						}
						else
						{
							_sharedUnsubscribeAction?.Invoke(topicKey);
						}
					}
					else
					{
						_topicRefCounts[topicKey] = refCount - 1;
					}
				}
			}
		}

		private static void ComThreadLoop()
		{
			try
			{
				_statusMessage = "Initializing COM...";
				Type typeFromProgID = Type.GetTypeFromProgID("Tos.RTD");
				if (typeFromProgID == null)
				{
					_statusMessage = "ERROR: Tos.RTD not registered";
					_lastErrorMessage = "Tos.RTD COM class not found. Is ThinkOrSwim running?";
					return;
				}
				_statusMessage = "Creating RTD server...";
				_rtdServer = Activator.CreateInstance(typeFromProgID);
				if (_rtdServer == null)
				{
					_statusMessage = "ERROR: Could not create Tos.RTD";
					_lastErrorMessage = "Activator.CreateInstance returned null";
					return;
				}
				_updateSink = new RtdUpdateSink();
				_statusMessage = "Calling ServerStart...";
				int startResult = 0;
				try
				{
					dynamic rawStartResult = _rtdServer.ServerStart(_updateSink);
					try
					{
						startResult = Convert.ToInt32(rawStartResult);
					}
					catch
					{
						startResult = (((rawStartResult != null) ? true : false) ? 1 : 0);
					}
				}
				catch (Exception ex)
				{
					_statusMessage = "ERROR: ServerStart failed";
					_lastErrorMessage = "ServerStart exception: " + ex.Message;
					return;
				}
				if (startResult < 0)
				{
					_statusMessage = $"ERROR: ServerStart={startResult}";
					_lastErrorMessage = $"ServerStart returned {startResult}";
					return;
				}
				_isConnected = true;
				_statusMessage = "Connected to TOS RTD ✓";
				_lastErrorMessage = "";
				while (_isRunning)
				{
					_loopCount++;
					try
					{
						Application.DoEvents();
						for (int i = 0; i < 100; i++)
						{
							if (!_unsubscribeQueue.TryDequeue(out string topicKeyToUnsub))
							{
								break;
							}
							UnsubscribeTopicInternal(topicKeyToUnsub);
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
					}
					catch (Exception ex2)
					{
						_lastErrorMessage = "Loop error: " + ex2.Message;
					}
					Thread.Sleep(100);
				}
			}
			catch (Exception ex3)
			{
				_statusMessage = "FATAL: " + ex3.Message;
				_lastErrorMessage = ex3.ToString();
			}
			finally
			{
				TerminateComServer();
			}
		}

		private static void SubscribeTopicInternal(string quoteType, string symbol)
		{
			if (_rtdServer == null)
			{
				return;
			}
			string topicKey = symbol + ":" + quoteType;
			lock (_engineStateLock)
			{
				if (_topicsByKey.ContainsKey(topicKey))
				{
					return;
				}
			}
			int topicId = -1;
			lock (_engineStateLock)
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
			dynamic initialValue = null;
			string connectError = null;
			try
			{
				object[] topicArgs = new object[2] { quoteType, symbol };
				bool newValues = true;
				initialValue = _rtdServer.ConnectData(topicId, ref topicArgs, ref newValues);
			}
			catch (Exception ex)
			{
				connectError = "A1:" + ex.Message;
				try
				{
					object[] topicArgsByVal = new object[2] { quoteType, symbol };
					bool newValuesByVal = true;
					initialValue = _rtdServer.ConnectData(topicId, topicArgsByVal, newValuesByVal);
					connectError = null;
				}
				catch (Exception ex2)
				{
					connectError = "A1:" + ex.Message + " | A2:" + ex2.Message;
					try
					{
						Array topicStringArray = new string[2] { quoteType, symbol };
						bool newValuesArr = true;
						initialValue = _rtdServer.ConnectData(topicId, ref topicStringArray, ref newValuesArr);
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
			if (initialValue != null)
			{
				try
				{
					topicInfo.Value = Convert.ToDouble(initialValue);
				}
				catch
				{
				}
				_sharedValues[topicKey] = topicInfo.Value;
			}
			lock (_engineStateLock)
			{
				_topicsById[topicId] = topicInfo;
				_topicsByKey[topicKey] = topicInfo;
			}
			_statusMessage = $"Connected — {_topicsById.Count} topics";
			_subscribeLog = _subscribeLog + "OK:" + topicKey + " ";
		}

		private static void UnsubscribeTopicInternal(string topicKey)
		{
			if (_rtdServer == null)
			{
				return;
			}
			int topicId = -1;
			lock (_engineStateLock)
			{
				if (_topicsByKey.TryGetValue(topicKey, out TopicInfo topicInfo))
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
				lock (_engineStateLock)
				{
					_topicsByKey.Remove(topicKey);
					_topicsById.Remove(topicId);
					_sharedValues.TryRemove(topicKey, out var _);
				}
			}
			lock (_engineStateLock)
			{
				_statusMessage = ((_topicsById.Count > 0) ? $"Connected — {_topicsById.Count} topics" : "Connected ✓");
			}
		}

		private static void RefreshRtdTopics()
		{
			if (_rtdServer == null)
			{
				return;
			}
			try
			{
				int topicCount = 0;
				dynamic rawData = _rtdServer.RefreshData(ref topicCount);
				bool isNullData = rawData == null;
				if (isNullData || topicCount == 0)
				{
					return;
				}
				if (!(rawData is object[,] dataMatrix))
				{
					try
					{
						Array genericArray = (Array)rawData;
						if (genericArray.Rank == 2)
						{
							int cols = genericArray.GetLength(1);
							for (int i = 0; i < cols; i++)
							{
								try
								{
									int topicId = Convert.ToInt32(genericArray.GetValue(0, i));
									object rawVal = genericArray.GetValue(1, i);
									UpdateTopicValue(topicId, rawVal);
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
						UpdateTopicValue(topicId, rawVal);
					}
					catch
					{
					}
				}
			}
			catch (Exception ex)
			{
				if (!ex.Message.Contains("RPC"))
				{
					_lastErrorMessage = "Refresh: " + ex.Message;
				}
			}
		}

		private static void UpdateTopicValue(int topicId, object rawValue)
		{
			lock (_engineStateLock)
			{
				if (!_topicsById.TryGetValue(topicId, out TopicInfo topicInfo))
				{
					return;
				}
				double numericValue = 0.0;
				if (rawValue != null)
				{
					try
					{
						numericValue = Convert.ToDouble(rawValue);
					}
					catch
					{
					}
				}
				topicInfo.Value = numericValue;
				topicInfo.LastUpdate = DateTime.UtcNow;
				string topicKey = topicInfo.Symbol + ":" + topicInfo.QuoteType;
				_sharedValues[topicKey] = numericValue;
			}
		}

		private static void TerminateComServer()
		{
			_isConnected = false;
			try
			{
				if (_rtdServer != null)
				{
					try
					{
						_rtdServer.ServerTerminate();
					}
					catch
					{
					}
					try
					{
						Marshal.ReleaseComObject(_rtdServer);
					}
					catch
					{
					}
					_rtdServer = null;
				}
			}
			catch
			{
			}
			_statusMessage = "Disconnected";
		}

		private static void OnIdleGraceTimerElapsed(object state)
		{
			lock (_engineStateLock)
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
			lock (_engineStateLock)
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

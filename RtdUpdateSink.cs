using System;
using System.Runtime.InteropServices;

namespace VelocityHub
{
	[ComVisible(true)]
	[ClassInterface(ClassInterfaceType.None)]
	public class RtdUpdateSink : IRTDUpdateEvent
	{
		public volatile bool HasUpdate;

		private int _heartbeatInterval = 200;

		public Action OnDisconnectAction;

		public int HeartbeatInterval
		{
			get
			{
				return _heartbeatInterval;
			}
			set
			{
				if (value > 0)
				{
					_heartbeatInterval = value;
				}
			}
		}

		public void UpdateNotify()
		{
			HasUpdate = true;
		}

		private int _disconnected;

		public void Disconnect()
		{
			HasUpdate = false;
			if (System.Threading.Interlocked.Exchange(ref _disconnected, 1) != 0)
			{
				return;
			}
			try
			{
				OnDisconnectAction?.Invoke();
			}
			catch
			{
			}
		}
	}
}

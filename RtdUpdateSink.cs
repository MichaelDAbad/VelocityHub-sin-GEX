using System.Runtime.InteropServices;

namespace VelocityHub
{
	[ComVisible(true)]
	[ClassInterface(ClassInterfaceType.None)]
	public class RtdUpdateSink : IRTDUpdateEvent
	{
		public volatile bool HasUpdate;

		private int _heartbeatInterval = 200;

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

		public void Disconnect()
		{
		}
	}
}

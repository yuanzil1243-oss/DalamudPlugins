using DeepDungeon.Fsd.Dalamud.moveHelper;
using System;
using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Navigation
{
	public sealed class NavigatorVNavAdapter : INavigator, IDisposable
	{
		private long _request;

		public bool PathfindAndMoveTo(Vector3 dest, bool alignCamera)
		{
			try
			{
				if (!VNav.Router.TryMove(dest, alignCamera, out var request)) return false;
				_request = request;
				return true;
			}
			catch
			{
				return false;
			}
		}

		public bool RepathTo(Vector3 dest, bool alignCamera)
		{
			CancelAll();
			return PathfindAndMoveTo(dest, alignCamera);
		}

		public void CancelAll()
		{
			if (_request == 0) return;
			VNav.Router.Stop(_request);
			_request = 0;
		}

		public void Dispose()
		{
			try { CancelAll(); } catch { }
		}
	}
}

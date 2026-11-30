using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace NotionSticky
{
    /// <summary>
    /// 앱을 한 번에 하나만 실행한다. 켜져 있는데 다시 실행하면 먼저 켜진 앱에 "창을 보여 달라"고 알린다.
    /// </summary>
    public sealed class SingleInstance : IDisposable
    {
        private const string Prefix = @"Local\NotionSticky_";

        private readonly Mutex _mutex = new(false, Prefix + "SingleInstance");
        private readonly EventWaitHandle _show = new(false, EventResetMode.AutoReset, Prefix + "Show");
        private readonly EventWaitHandle _shown = new(false, EventResetMode.AutoReset, Prefix + "Shown");
        private RegisteredWaitHandle? _listening;
        private bool _owned;

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int processId);

        /// <summary>이 실행이 앱이 되어도 되면 true.</summary>
        public bool TryOwn(TimeSpan wait)
        {
            try { _owned = _mutex.WaitOne(wait); }
            catch (AbandonedMutexException) { _owned = true; } // 먼저 켜진 앱이 비정상 종료됨
            return _owned;
        }

        /// <summary>먼저 켜진 앱에 창을 보여 달라고 한다. 대답이 있으면 true (종료 중이면 대답하지 않는다).</summary>
        public bool AskRunningAppToShow(TimeSpan wait)
        {
            AllowSetForegroundWindow(-1); // 먼저 켜진 앱이 창을 맨 앞으로 가져올 수 있게 한다
            _shown.Reset();
            _show.Set();
            return _shown.WaitOne(wait);
        }

        /// <summary>다른 실행의 요청을 기다린다. show 는 요청을 받아들였으면 true 를 돌려준다.</summary>
        public void Listen(Func<bool> show)
        {
            _show.Reset();
            _listening = ThreadPool.RegisterWaitForSingleObject(_show,
                (state, timedOut) => { if (show()) _shown.Set(); },
                null, Timeout.Infinite, false);
        }

        public void Dispose()
        {
            _listening?.Unregister(null);
            if (_owned) { _owned = false; _mutex.ReleaseMutex(); }
            _mutex.Dispose();
            _show.Dispose();
            _shown.Dispose();
        }
    }
}

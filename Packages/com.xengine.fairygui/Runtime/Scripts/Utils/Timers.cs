// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections.Generic;
using System.Threading;

using XEngine.Async;
using XEngine.Runtime;

namespace FairyGUI
{
    public delegate void TimerCallback(object? param);

    /// <summary>
    /// Frame-driven timer scheduler for FairyGUI. Uses <see cref="XTask"/> for async/delayed
    /// tasks instead of Unity <c>IEnumerator</c> coroutines.
    /// </summary>
    public class Timers
    {
        public static int repeat;
        public static float time;

        public static bool catchCallbackExceptions = false;

        private readonly Dictionary<TimerCallback, Anymous_T> _items;
        private readonly Dictionary<TimerCallback, Anymous_T> _toAdd;
        private readonly List<Anymous_T> _toRemove;
        private readonly List<Anymous_T> _pool;

        private static Timers? _inst;

        public static Timers inst
        {
            get
            {
                if (_inst == null)
                    _inst = new Timers();
                return _inst;
            }
        }

        [OnAssemblyUnload]
        internal static void ResetStatics()
        {
            _inst = null;
            repeat = 0;
            time = 0f;
            catchCallbackExceptions = false;
        }

        public Timers()
        {
            _inst = this;
            _items = new Dictionary<TimerCallback, Anymous_T>();
            _toAdd = new Dictionary<TimerCallback, Anymous_T>();
            _toRemove = new List<Anymous_T>();
            _pool = new List<Anymous_T>(100);
        }

        public void Add(float interval, int repeatCount, TimerCallback callback)
        {
            Add(interval, repeatCount, callback, null);
        }

        /// <summary>
        /// Schedules a callback.
        /// <paramref name="interval"/> is in seconds; <paramref name="repeatCount"/> = 0 loops
        /// indefinitely, otherwise specifies the execution count.
        /// </summary>
        public void Add(float interval, int repeatCount, TimerCallback callback, object? callbackParam)
        {
            if (callback == null)
            {
                Debug.LogWarning("FairyGUI: timer callback is null, " + interval + "," + repeatCount);
                return;
            }

            if (_items.TryGetValue(callback, out Anymous_T? t))
            {
                t.Set(interval, repeatCount, callback, callbackParam);
                t.elapsed = 0f;
                t.deleted = false;
                return;
            }

            if (_toAdd.TryGetValue(callback, out t))
            {
                t.Set(interval, repeatCount, callback, callbackParam);
                return;
            }

            t = GetFromPool();
            t.interval = interval;
            t.repeat = repeatCount;
            t.callback = callback;
            t.param = callbackParam;
            _toAdd[callback] = t;
        }

        public void CallLater(TimerCallback callback)
        {
            Add(0.001f, 1, callback);
        }

        public void CallLater(TimerCallback callback, object? callbackParam)
        {
            Add(0.001f, 1, callback, callbackParam);
        }

        public void AddUpdate(TimerCallback callback)
        {
            Add(0.001f, 0, callback);
        }

        public void AddUpdate(TimerCallback callback, object? callbackParam)
        {
            Add(0.001f, 0, callback, callbackParam);
        }

        /// <summary>
        /// Schedules an asynchronous XTask coroutine on the engine frame loop (replaces Unity's
        /// <c>StartCoroutine(IEnumerator)</c>).
        /// </summary>
        public void StartTask(Func<CancellationToken, XTask> taskFactory, CancellationToken cancellationToken = default)
        {
            if (taskFactory == null)
                return;

            RunTaskAsync(taskFactory, cancellationToken).Forget();
        }

        private static async XTaskVoid RunTaskAsync(Func<CancellationToken, XTask> taskFactory, CancellationToken cancellationToken)
        {
            try
            {
                await taskFactory(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // Expected on cancellation.
            }
            catch (Exception e)
            {
                if (catchCallbackExceptions)
                    Debug.LogWarning("FairyGUI: XTask error > " + e.Message);
                else
                    Debug.LogError("FairyGUI: XTask error > " + e);
            }
        }

        /// <summary>Awaits <paramref name="seconds"/> on XEngine's XTask frame loop.</summary>
        public static XTask DelayAsync(float seconds, bool ignoreTimeScale = true, CancellationToken cancellationToken = default)
        {
            return XTask.Delay(
                TimeSpan.FromSeconds(Math.Max(0f, seconds)),
                ignoreTimeScale ? DelayType.IgnoreTimeScale : DelayType.DeltaTime,
                FrameTiming.Update,
                cancellationToken);
        }

        public bool Exists(TimerCallback callback)
        {
            if (callback == null)
                return false;

            if (_toAdd.ContainsKey(callback))
                return true;

            if (_items.TryGetValue(callback, out Anymous_T? at))
                return !at.deleted;

            return false;
        }

        public void Remove(TimerCallback callback)
        {
            if (callback == null)
                return;

            if (_toAdd.TryGetValue(callback, out Anymous_T? t))
            {
                _toAdd.Remove(callback);
                ReturnToPool(t);
            }

            if (_items.TryGetValue(callback, out t))
                t.deleted = true;
        }

        public void Clear()
        {
            _items.Clear();
            _toAdd.Clear();
            _toRemove.Clear();
        }

        private Anymous_T GetFromPool()
        {
            int cnt = _pool.Count;
            if (cnt > 0)
            {
                Anymous_T t = _pool[cnt - 1];
                _pool.RemoveAt(cnt - 1);
                t.deleted = false;
                t.elapsed = 0f;
                return t;
            }
            return new Anymous_T();
        }

        private void ReturnToPool(Anymous_T t)
        {
            t.callback = null;
            t.param = null;
            _pool.Add(t);
        }

        public void Update()
        {
            Update(FairyTime.unscaledDeltaTime);
        }

        public void Update(float dt)
        {
            time = FairyTime.unscaledTime;

            if (_items.Count > 0)
            {
                Dictionary<TimerCallback, Anymous_T>.Enumerator iter = _items.GetEnumerator();
                while (iter.MoveNext())
                {
                    Anymous_T i = iter.Current.Value;
                    if (i.deleted)
                    {
                        _toRemove.Add(i);
                        continue;
                    }

                    i.elapsed += dt;
                    if (i.elapsed < i.interval)
                        continue;

                    i.elapsed -= i.interval;
                    if (i.elapsed < 0f || i.elapsed > 0.03f)
                        i.elapsed = 0f;

                    if (i.repeat > 0)
                    {
                        i.repeat--;
                        if (i.repeat == 0)
                        {
                            i.deleted = true;
                            _toRemove.Add(i);
                        }
                    }

                    repeat = i.repeat;
                    if (i.callback != null)
                    {
                        if (catchCallbackExceptions)
                        {
                            try
                            {
                                i.callback(i.param);
                            }
                            catch (Exception e)
                            {
                                i.deleted = true;
                                Debug.LogWarning("FairyGUI: timer(interval=" + i.interval + ", repeat=" + i.repeat + ") callback error > " + e.Message);
                            }
                        }
                        else
                        {
                            i.callback(i.param);
                        }
                    }
                }
                iter.Dispose();
            }

            int len = _toRemove.Count;
            if (len > 0)
            {
                for (int k = 0; k < len; k++)
                {
                    Anymous_T i = _toRemove[k];
                    if (i.deleted && i.callback != null)
                    {
                        _items.Remove(i.callback);
                        ReturnToPool(i);
                    }
                }
                _toRemove.Clear();
            }

            if (_toAdd.Count > 0)
            {
                Dictionary<TimerCallback, Anymous_T>.Enumerator iter = _toAdd.GetEnumerator();
                while (iter.MoveNext())
                    _items[iter.Current.Key] = iter.Current.Value;
                iter.Dispose();
                _toAdd.Clear();
            }
        }

        private sealed class Anymous_T
        {
            public float interval;
            public int repeat;
            public TimerCallback? callback;
            public object? param;

            public float elapsed;
            public bool deleted;

            public void Set(float interval, int repeat, TimerCallback callback, object? param)
            {
                this.interval = interval;
                this.repeat = repeat;
                this.callback = callback;
                this.param = param;
            }
        }
    }
}

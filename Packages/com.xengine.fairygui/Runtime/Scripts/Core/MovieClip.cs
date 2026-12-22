// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using XEngine.Runtime;

namespace FairyGUI
{
    /// <summary>
    /// Frame-by-frame sprite animation display object driven by <see cref="Timers"/>.
    /// </summary>
    public class MovieClip : Image
    {
        public class Frame
        {
            public NTexture? texture;
            public float addDelay;
        }

        public float interval;
        public bool swing;
        public float repeatDelay;
        public float timeScale;
        public bool ignoreEngineTimeScale;

        private Frame[]? _frames;
        private int _frameCount;
        private int _frame;
        private bool _playing;
        private int _start;
        private int _end;
        private int _times;
        private int _endAt;
        private int _status; // 0-none, 1-next loop, 2-ending, 3-ended

        private float _frameElapsed;
        private bool _reversed;
        private int _repeatedCount;
        private readonly TimerCallback _timerDelegate;

        private EventListener? _onPlayEnd;

        public MovieClip()
        {
            interval = 0.1f;
            _playing = true;
            _timerDelegate = OnTimer;
            timeScale = 1f;
            ignoreEngineTimeScale = false;

            onAddedToStage.Add(OnAddedToStage);
            onRemovedFromStage.Add(OnRemoveFromStage);

            SetPlaySettings();
        }

        public EventListener onPlayEnd => _onPlayEnd ??= new EventListener(this, "onPlayEnd");

        public Frame[]? frames
        {
            get => _frames;
            set
            {
                _frames = value;
                _scale9Grid = null;
                _scaleByTile = false;

                if (_frames == null)
                {
                    _frameCount = 0;
                    graphics!.texture = null;
                    CheckTimer();
                    return;
                }

                _frameCount = _frames.Length;

                if (_end == -1 || _end > _frameCount - 1)
                    _end = _frameCount - 1;
                if (_endAt == -1 || _endAt > _frameCount - 1)
                    _endAt = _frameCount - 1;

                if (_frame < 0 || _frame > _frameCount - 1)
                    _frame = _frameCount - 1;

                InvalidateBatchingState();

                _frameElapsed = 0f;
                _repeatedCount = 0;
                _reversed = false;

                DrawFrame();
                CheckTimer();
            }
        }

        public bool playing
        {
            get => _playing;
            set
            {
                if (_playing != value)
                {
                    _playing = value;
                    CheckTimer();
                }
            }
        }

        public int frame
        {
            get => _frame;
            set
            {
                if (_frame != value)
                {
                    if (_frames != null && value >= _frameCount)
                        value = _frameCount - 1;

                    _frame = value;
                    _frameElapsed = 0f;
                    DrawFrame();
                }
            }
        }

        public void Rewind()
        {
            _frame = 0;
            _frameElapsed = 0f;
            _reversed = false;
            _repeatedCount = 0;
            DrawFrame();
        }

        public void SyncStatus(MovieClip anotherMc)
        {
            _frame = anotherMc._frame;
            _frameElapsed = anotherMc._frameElapsed;
            _reversed = anotherMc._reversed;
            _repeatedCount = anotherMc._repeatedCount;
            DrawFrame();
        }

        public void Advance(float time)
        {
            if (_frames == null || _frameCount == 0)
                return;

            int beginFrame = _frame;
            bool beginReversed = _reversed;
            float backupTime = time;
            while (true)
            {
                float tt = interval + _frames[_frame].addDelay;
                if (_frame == 0 && _repeatedCount > 0)
                    tt += repeatDelay;
                if (time < tt)
                {
                    _frameElapsed = 0f;
                    break;
                }

                time -= tt;

                if (swing)
                {
                    if (_reversed)
                    {
                        _frame--;
                        if (_frame <= 0)
                        {
                            _frame = 0;
                            _repeatedCount++;
                            _reversed = !_reversed;
                        }
                    }
                    else
                    {
                        _frame++;
                        if (_frame > _frameCount - 1)
                        {
                            _frame = Mathf.Max(0, _frameCount - 2);
                            _repeatedCount++;
                            _reversed = !_reversed;
                        }
                    }
                }
                else
                {
                    _frame++;
                    if (_frame > _frameCount - 1)
                    {
                        _frame = 0;
                        _repeatedCount++;
                    }
                }

                if (_frame == beginFrame && _reversed == beginReversed)
                {
                    float roundTime = backupTime - time;
                    if (roundTime > 0f)
                        time -= Mathf.FloorToInt(time / roundTime) * roundTime;
                    else
                        break;
                }
            }

            DrawFrame();
        }

        public void SetPlaySettings()
        {
            SetPlaySettings(0, -1, 0, -1);
        }

        public void SetPlaySettings(int start, int end, int times, int endAt)
        {
            _start = start;
            _end = end;
            if (_end == -1 || _end > _frameCount - 1)
                _end = _frameCount - 1;
            _times = times;
            _endAt = endAt;
            if (_endAt == -1)
                _endAt = _end;
            _status = 0;
            this.frame = start;
        }

        private void OnAddedToStage()
        {
            if (_playing && _frameCount > 0)
                Timers.inst.AddUpdate(_timerDelegate);
        }

        private void OnRemoveFromStage()
        {
            Timers.inst.Remove(_timerDelegate);
        }

        private void CheckTimer()
        {
            if (_playing && _frameCount > 0 && stage != null)
                Timers.inst.AddUpdate(_timerDelegate);
            else
                Timers.inst.Remove(_timerDelegate);
        }

        private void OnTimer(object? param)
        {
            if (!_playing || _frameCount == 0 || _status == 3 || _frames == null)
                return;

            float dt;
            if (ignoreEngineTimeScale)
            {
                dt = FairyTime.unscaledDeltaTime;
                if (dt > 0.1f)
                    dt = 0.1f;
            }
            else
            {
                dt = FairyTime.deltaTime;
            }

            if (timeScale != 1f)
                dt *= timeScale;

            _frameElapsed += dt;
            float tt = interval + _frames[_frame].addDelay;
            if (_frame == 0 && _repeatedCount > 0)
                tt += repeatDelay;
            if (_frameElapsed < tt)
                return;

            _frameElapsed -= tt;
            if (_frameElapsed > interval)
                _frameElapsed = interval;

            if (swing)
            {
                if (_reversed)
                {
                    _frame--;
                    if (_frame <= 0)
                    {
                        _frame = 0;
                        _repeatedCount++;
                        _reversed = !_reversed;
                    }
                }
                else
                {
                    _frame++;
                    if (_frame > _frameCount - 1)
                    {
                        _frame = Mathf.Max(0, _frameCount - 2);
                        _repeatedCount++;
                        _reversed = !_reversed;
                    }
                }
            }
            else
            {
                _frame++;
                if (_frame > _frameCount - 1)
                {
                    _frame = 0;
                    _repeatedCount++;
                }
            }

            if (_status == 1)
            {
                _frame = _start;
                _frameElapsed = 0f;
                _status = 0;
                DrawFrame();
            }
            else if (_status == 2)
            {
                _frame = _endAt;
                _frameElapsed = 0f;
                _status = 3;
                DrawFrame();

                DispatchEvent("onPlayEnd", null);
            }
            else
            {
                DrawFrame();
                if (_frame == _end)
                {
                    if (_times > 0)
                    {
                        _times--;
                        if (_times == 0)
                            _status = 2;
                        else
                            _status = 1;
                    }
                    else if (_start != 0)
                    {
                        _status = 1;
                    }
                }
            }
        }

        private void DrawFrame()
        {
            if (_frames != null && _frameCount > 0 && _frame >= 0 && _frame < _frameCount)
            {
                Frame f = _frames[_frame];
                graphics!.texture = f.texture;
            }
        }
    }
}

// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Threading;

using XEngine.Async;

namespace FairyGUI
{
    /// <summary>
    /// Typewriter text reveal effect. Call <see cref="Start"/> then advance via <see cref="Print()"/>
    /// or run asynchronously via <see cref="PrintAllAsync"/> / <see cref="PrintAll"/> over <see cref="XTask"/>.
    /// </summary>
    public partial class TypingEffect
    {
        protected TextField _textField;
        protected int _printIndex;
        protected bool _started;
        private CancellationTokenSource? _cts;

        public TypingEffect(TextField textField)
        {
            _textField = textField;
        }

        public TypingEffect(GTextField textField)
        {
            if (textField is GRichTextField)
                _textField = ((RichTextField)textField.displayObject).textField;
            else
                _textField = (TextField)textField.displayObject;
        }

        public int totalTimes
        {
            get
            {
                int times = 0;
                string parsed = _textField.parsedText;
                for (int i = 0; i < parsed.Length; i++)
                {
                    if (!char.IsWhiteSpace(parsed[i]))
                        times++;
                }
                if (_textField.richTextField != null)
                {
                    for (int i = 0; i < _textField.richTextField.htmlElementCount; i++)
                    {
                        if (_textField.richTextField.GetHtmlElementAt(i).isEntity)
                            times++;
                    }
                }
                return times;
            }
        }

        public void Start()
        {
            CancelPendingAsync();

            if (_textField.SetTypingEffectPos(0) != -1)
            {
                _started = true;
                _printIndex = 1;

                if (_textField.richTextField != null)
                {
                    int ec = _textField.richTextField.htmlElementCount;
                    for (int i = 0; i < ec; i++)
                        _textField.richTextField.ShowHtmlObject(i, false);
                }
            }
            else
            {
                _started = false;
            }
        }

        public bool Print()
        {
            if (!_started)
                return false;

            _printIndex = _textField.SetTypingEffectPos(_printIndex);
            if (_printIndex != -1)
                return true;

            _started = false;
            return false;
        }

        /// <summary>
        /// Asynchronously reveals all remaining characters at <paramref name="interval"/> seconds per step
        /// using XEngine's zero-allocation <see cref="XTask"/> frame loop.
        /// </summary>
        public async XTask PrintAllAsync(float interval, CancellationToken cancellationToken = default)
        {
            while (Print())
            {
                if (interval > 0f)
                {
                    await XTask.Delay(TimeSpan.FromSeconds(interval), DelayType.DeltaTime, FrameTiming.Update, cancellationToken);
                }
                else
                {
                    await XTask.NextFrame(FrameTiming.Update, cancellationToken);
                }
            }
        }

        public void PrintAll(float interval)
        {
            CancelPendingAsync();
            _cts = new CancellationTokenSource();
            PrintAllFireAndForget(interval, _cts.Token).Forget();
        }

        private async XTaskVoid PrintAllFireAndForget(float interval, CancellationToken cancellationToken)
        {
            try
            {
                await PrintAllAsync(interval, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // Expected when Cancel() or Start() is called mid-effect.
            }
        }

        public void Cancel()
        {
            CancelPendingAsync();
            if (!_started)
                return;

            _started = false;
            _textField.SetTypingEffectPos(-1);
        }

        private void CancelPendingAsync()
        {
            if (_cts != null)
            {
                _cts.Cancel();
                _cts.Dispose();
                _cts = null;
            }
        }
    }
}

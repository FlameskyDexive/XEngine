// Ported from FairyGUI-unity ModalWaitingMain (MIT License) for XEngine using XTask.

using System;
using System.Threading;

using FairyGUI;

using XEngine.Async;
using XEngine.Runtime;

namespace FairyGUI.Samples
{
    public sealed class ModalWaitingSample : MonoBehaviour
    {
        private GComponent? _mainView;
        private CancellationTokenSource? _cts;

        public override void Start()
        {
            UIConfig.globalModalWaiting = "ui://ModalWaiting/GlobalModalWaiting";
            UIConfig.windowModalWaiting = "ui://ModalWaiting/WindowModalWaiting";

            UIPanel? panel = GameObject.GetComponent<UIPanel>();
            _mainView = panel?.ui;
            if (_mainView == null)
                return;

            _cts = new CancellationTokenSource();
            WaitSomeTimeAsync(_cts.Token).Forget();
        }

        public override void OnDispose()
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
            base.OnDispose();
        }

        private async XTaskVoid WaitSomeTimeAsync(CancellationToken ct)
        {
            GRoot.inst.ShowModalWait();
            await XTask.Delay(TimeSpan.FromSeconds(3), cancellationToken: ct);
            GRoot.inst.CloseModalWait();
        }
    }
}

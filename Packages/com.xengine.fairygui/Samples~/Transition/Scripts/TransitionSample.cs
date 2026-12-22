// Ported from FairyGUI-unity TransitionMain (MIT License) for XEngine.

using FairyGUI;

using XEngine.Runtime;

namespace FairyGUI.Samples
{
    public sealed class TransitionSample : MonoBehaviour
    {
        private GComponent? _mainView;
        private GGroup? _btnGroup;
        private GComponent? _g1;
        private GComponent? _g2;
        private GComponent? _g3;
        private GComponent? _g4;
        private GComponent? _g5;
        private GComponent? _g6;

        public override void Start()
        {
            UIPanel? panel = GameObject.GetComponent<UIPanel>();
            _mainView = panel?.ui;
            if (_mainView == null)
                return;

            _btnGroup = _mainView.GetChild("g0")?.asGroup;
            _g1 = UIPackage.CreateObject("Transition", "BOSS")?.asCom;
            _g2 = UIPackage.CreateObject("Transition", "BOSS_SKILL")?.asCom;
            _g3 = UIPackage.CreateObject("Transition", "TRAP")?.asCom;
            _g4 = UIPackage.CreateObject("Transition", "GoodHit")?.asCom;
            _g5 = UIPackage.CreateObject("Transition", "PowerUp")?.asCom;
            _g6 = UIPackage.CreateObject("Transition", "PathDemo")?.asCom;

            _mainView.GetChild("btn0")?.onClick.Add(() => PlayEffect(_g1));
            _mainView.GetChild("btn1")?.onClick.Add(() => PlayEffect(_g2));
            _mainView.GetChild("btn2")?.onClick.Add(() => PlayEffect(_g3));
            _mainView.GetChild("btn3")?.onClick.Add(() => PlayEffect(_g4));
            _mainView.GetChild("btn4")?.onClick.Add(() => PlayEffect(_g5));
            _mainView.GetChild("btn5")?.onClick.Add(() => PlayEffect(_g6));
        }

        private void PlayEffect(GComponent? target)
        {
            if (target == null)
                return;

            if (_btnGroup != null)
                _btnGroup.visible = false;
            GRoot.inst.AddChild(target);
            Transition? t = target.GetTransition("t0");
            if (t != null)
            {
                t.Play(() =>
                {
                    if (_btnGroup != null)
                        _btnGroup.visible = true;
                    GRoot.inst.RemoveChild(target);
                });
            }
        }
    }
}

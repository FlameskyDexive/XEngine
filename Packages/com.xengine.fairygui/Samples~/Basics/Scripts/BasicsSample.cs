// Ported from FairyGUI-unity BasicsMain (MIT License) for XEngine.

using System.Collections.Generic;

using FairyGUI;

using XEngine.Runtime;

namespace FairyGUI.Samples
{
    public sealed class BasicsSample : MonoBehaviour
    {
        private GComponent? _mainView;
        private GObject? _backBtn;
        private GComponent? _demoContainer;
        private Controller? _viewController;
        private readonly Dictionary<string, GComponent> _demoObjects = new();

        public override void Start()
        {
            UIPanel? panel = GameObject.GetComponent<UIPanel>();
            _mainView = panel?.ui;
            if (_mainView == null)
                return;

            UIConfig.verticalScrollBar = "ui://Basics/ScrollBar_VT";
            UIConfig.horizontalScrollBar = "ui://Basics/ScrollBar_HZ";
            UIConfig.popupMenu = "ui://Basics/PopupMenu";

            _backBtn = _mainView.GetChild("btn_Back");
            if (_backBtn != null)
            {
                _backBtn.visible = false;
                _backBtn.onClick.Add(OnClickBack);
            }

            _demoContainer = _mainView.GetChild("container")?.asCom;
            _viewController = _mainView.GetController("c1");

            int cnt = _mainView.numChildren;
            for (int i = 0; i < cnt; i++)
            {
                GObject obj = _mainView.GetChildAt(i);
                if (obj.group != null && obj.group.name == "btns")
                    obj.onClick.Add(RunDemo);
            }
        }

        private void RunDemo(EventContext context)
        {
            if (context.sender is not GObject sender || string.IsNullOrEmpty(sender.name) || sender.name.Length <= 4)
                return;

            string type = sender.name.Substring(4);
            if (!_demoObjects.TryGetValue(type, out GComponent? demo))
            {
                demo = UIPackage.CreateObject("Basics", "Demo_" + type)?.asCom;
                if (demo == null)
                    return;
                _demoObjects[type] = demo;
            }

            _demoContainer?.RemoveChildren();
            _demoContainer?.AddChild(demo);
            if (_viewController != null)
                _viewController.selectedIndex = 1;
            if (_backBtn != null)
                _backBtn.visible = true;
        }

        private void OnClickBack()
        {
            if (_viewController != null)
                _viewController.selectedIndex = 0;
            if (_backBtn != null)
                _backBtn.visible = false;
        }
    }
}

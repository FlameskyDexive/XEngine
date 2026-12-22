// Ported from FairyGUI-unity BagMain / BagWindow (MIT License) for XEngine.

using FairyGUI;

using XEngine.Runtime;

namespace FairyGUI.Samples
{
    public sealed class BagSample : MonoBehaviour
    {
        private GComponent? _mainView;
        private BagDemoWindow? _bagWindow;

        public override void Start()
        {
            GRoot.inst.SetContentScaleFactor(1136, 640);

            UIPanel? panel = GameObject.GetComponent<UIPanel>();
            _mainView = panel?.ui;
            if (_mainView == null)
                return;

            _bagWindow = new BagDemoWindow();
            _mainView.GetChild("bagBtn")?.onClick.Add(() => _bagWindow.Show());
        }

        private sealed class BagDemoWindow : Window
        {
            private GList? _list;

            protected override void OnInit()
            {
                contentPane = UIPackage.CreateObject("Bag", "BagWin")?.asCom;
                Center();
                if (contentPane == null)
                    return;

                _list = contentPane.GetChild("list")?.asList;
                if (_list != null)
                {
                    _list.onClickItem.Add(OnClickItem);
                    _list.itemRenderer = RenderListItem;
                    _list.numItems = 45;
                }
            }

            private static void RenderListItem(int index, GObject obj)
            {
                GButton? button = obj.asButton;
                if (button != null)
                    button.title = ((index + 1) * 5).ToString();
            }

            private void OnClickItem(EventContext context)
            {
                if (context.data is GButton item && contentPane != null)
                {
                    GObject? label = contentPane.GetChild("n13");
                    if (label != null)
                        label.text = item.title;
                }
            }
        }
    }
}

// Ported from FairyGUI-unity ScrollPaneMain (MIT License) for XEngine.

using FairyGUI;

using XEngine.Runtime;

namespace FairyGUI.Samples
{
    public sealed class ScrollPaneSample : MonoBehaviour
    {
        private GComponent? _mainView;
        private GList? _list;

        public override void Start()
        {
            UIPanel? panel = GameObject.GetComponent<UIPanel>();
            _mainView = panel?.ui;
            if (_mainView == null)
                return;

            _list = _mainView.GetChild("list")?.asList;
            if (_list != null)
            {
                _list.itemRenderer = RenderListItem;
                _list.SetVirtual();
                _list.numItems = 1000;
            }
        }

        private static void RenderListItem(int index, GObject obj)
        {
            GButton? item = obj.asButton;
            if (item == null)
                return;

            item.title = "Item " + index;
            if (item.scrollPane != null)
                item.scrollPane.posX = 0f;
        }
    }
}

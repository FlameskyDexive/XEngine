// Ported from FairyGUI-unity TreeViewMain (MIT License) for XEngine.

using FairyGUI;

using XEngine.Runtime;

namespace FairyGUI.Samples
{
    public sealed class TreeViewSample : MonoBehaviour
    {
        private GComponent? _mainView;
        private GTree? _tree2;

        public override void Start()
        {
            UIPanel? panel = GameObject.GetComponent<UIPanel>();
            _mainView = panel?.ui;
            if (_mainView == null)
                return;

            _tree2 = _mainView.GetChild("tree2")?.asTree;
            if (_tree2 == null)
                return;

            _tree2.treeNodeRender = RenderTreeNode;

            GTreeNode topNode = new(true) { data = "I'm a top node" };
            _tree2.rootNode.AddChild(topNode);
            for (int i = 0; i < 5; i++)
                topNode.AddChild(new GTreeNode(false) { data = "Hello " + i });

            GTreeNode folder = new(true) { data = "A folder node" };
            topNode.AddChild(folder);
            for (int i = 0; i < 5; i++)
                folder.AddChild(new GTreeNode(false) { data = "Good " + i });

            for (int i = 0; i < 3; i++)
                topNode.AddChild(new GTreeNode(false) { data = "World " + i });
        }

        private static void RenderTreeNode(GTreeNode node, GComponent obj)
        {
            if (node.isFolder)
            {
                obj.text = (string?)node.data ?? string.Empty;
            }
            else if (node.data is string[] pair && pair.Length >= 2)
            {
                obj.icon = pair[1];
                obj.text = pair[0];
            }
            else
            {
                obj.icon = "ui://TreeView/file";
                obj.text = (string?)node.data ?? string.Empty;
            }
        }
    }
}

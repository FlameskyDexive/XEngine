
namespace FairyGUI.Utils
{
    public interface IHtmlPageContext
    {
        IHtmlObject? CreateObject(RichTextField owner, HtmlElement element);
        void FreeObject(IHtmlObject obj);

        NTexture? GetImageTexture(IHtmlObject image);
        void FreeImageTexture(IHtmlObject image, NTexture? texture);
    }
}

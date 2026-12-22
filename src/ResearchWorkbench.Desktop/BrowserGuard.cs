using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace ResearchWorkbench.Desktop;

internal static class BrowserGuard
{
    public static async Task<CoreWebView2> StartAsync(WebView2 view, string profile, bool reader, Action<string> denied,
        bool browsing = false)
    {
        var env = await CoreWebView2Environment.CreateAsync(null,profile);
        await view.EnsureCoreWebView2Async(env);
        var web=view.CoreWebView2;
        view.AllowExternalDrop=false;
        web.Settings.AreHostObjectsAllowed=false;
        web.Settings.IsWebMessageEnabled=reader;
        web.Settings.IsScriptEnabled=reader || browsing;
        web.Settings.AreDefaultContextMenusEnabled=false;
        web.Settings.AreDefaultScriptDialogsEnabled=browsing;
        web.Settings.AreDevToolsEnabled=false;
        web.Settings.AreBrowserAcceleratorKeysEnabled=false;
        web.Settings.IsZoomControlEnabled=browsing;
        web.Settings.IsStatusBarEnabled=false;
        web.Settings.IsGeneralAutofillEnabled=false;
        web.Settings.IsPasswordAutosaveEnabled=false;
        web.Settings.HiddenPdfToolbarItems = CoreWebView2PdfToolbarItems.Print | CoreWebView2PdfToolbarItems.SaveAs |
            (browsing?0:CoreWebView2PdfToolbarItems.Save);
        web.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
        web.LaunchingExternalUriScheme+=(_,e)=>{ e.Cancel=true;denied(e.Uri); };
        if (!browsing)
        {
            web.NewWindowRequested+=(_,e)=>{ e.Handled=true;denied(e.Uri); };
            web.FrameNavigationStarting+=(_,e)=>{ e.Cancel=true;denied(e.Uri); };
            web.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
        }
        web.ServerCertificateErrorDetected+=(_,e)=>{ e.Action=CoreWebView2ServerCertificateErrorAction.Cancel;denied(e.RequestUri); };
        web.BasicAuthenticationRequested+=(_,e)=>e.Cancel=true;
        web.ClientCertificateRequested+=(_,e)=>{e.Cancel=true;e.Handled=true;};
        if(!browsing)web.SaveAsUIShowing+=(_,e)=>{e.Cancel=true;denied(web.Source);};
        if (reader) web.DownloadStarting+=(_,e)=>{e.Cancel=true;e.Handled=true;};
        else
        {
            await web.CallDevToolsProtocolMethodAsync("Page.setInterceptFileChooserDialog","{\"enabled\":true}");
            web.Settings.AreDefaultContextMenusEnabled=true;
        }
        return web;
    }

    public static CoreWebView2WebResourceResponse Block(CoreWebView2 web) =>
        web.Environment.CreateWebResourceResponse(new MemoryStream(),403,"Denied","Content-Type: text/plain");
}

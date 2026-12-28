using System.Windows;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private PresentationWindow? presentationWindow;
    private void OpenPresentationClick(object sender,RoutedEventArgs e)
    {
        if(presentationWindow!=null){if(presentationWindow.WindowState==WindowState.Minimized)presentationWindow.WindowState=WindowState.Normal;presentationWindow.Activate();return;}
        // Unowned management window: the main window can be brought in front.
        presentationWindow=new PresentationWindow(library,Path.Combine(library.Paths.Home,"presentation-clock.txt"));
        presentationWindow.LibraryChanged+=()=>{if(InTrash && !exiting)Run(()=>ReloadCatalogAsync());};
        presentationWindow.Closed+=(_,_)=>presentationWindow=null;
        presentationWindow.Show();
    }
    private async Task ClosePresentationAsync()
    {
        if(presentationWindow is {} window)await window.CloseAsync();
    }
}

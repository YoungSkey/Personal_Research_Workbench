using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ResearchWorkbench.Desktop;

internal static class WindowCorners
{
    private const int DwmWindowCornerPreference=33;
    private const int DoNotRound=1;
    private const int Round=2;

    internal static void Attach(Window window)
    {
        window.SourceInitialized+=(_,_)=>Apply(window,window.WindowState!=WindowState.Maximized);
        window.StateChanged+=(_,_)=>Apply(window,window.WindowState!=WindowState.Maximized);
    }

    internal static void SetRounded(Window window,bool rounded)=>Apply(window,rounded);

    private static void Apply(Window window,bool rounded)
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))return;
        var handle=new WindowInteropHelper(window).Handle;
        if(handle==IntPtr.Zero)return;
        int preference=rounded?Round:DoNotRound;
        _=DwmSetWindowAttribute(handle,DwmWindowCornerPreference,ref preference,sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int valueSize);
}

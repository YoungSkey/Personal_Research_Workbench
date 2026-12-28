using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace ResearchWorkbench.Desktop;

// A native, click-through pointer window is necessary because WPF visuals cannot
// be composed on top of a native HWND-based slideshow.
internal sealed class PresentationLaser : IDisposable
{
    private readonly Window owner;
    private readonly PresentationHost host;
    private readonly Window dot;
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(30)};
    private IntPtr handle;
    public PresentationLaser(Window owner,PresentationHost host)
    {
        this.owner=owner;this.host=host;
        dot=new Window{Owner=owner,Width=18,Height=18,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,
            AllowsTransparency=true,Background=Brushes.Transparent,ShowActivated=false,ShowInTaskbar=false,Topmost=true,
            Content=new Ellipse{Fill=Brushes.Red,Stroke=Brushes.White,StrokeThickness=2}};
        handle=new WindowInteropHelper(dot).EnsureHandle();
        SetWindowLongPtr(handle,-20,new IntPtr(GetWindowLongPtr(handle,-20).ToInt64()|0x080000A0));
        timer.Tick+=(_,_)=>Update();
        timer.Start();
    }
    private void Update()
    {
        if(host.HostHandle==IntPtr.Zero || !GetCursorPos(out var point) || !GetWindowRect(host.HostHandle,out var rect))
        {dot.Hide();return;}
        var hit=WindowFromPoint(point);
        var foreground=GetForegroundWindow();
        var audience=new WindowInteropHelper(owner).Handle;
        var presenter=owner.Owner is {} parent?new WindowInteropHelper(parent).Handle:IntPtr.Zero;
        if((foreground!=audience && foreground!=presenter) ||
            point.X<rect.Left || point.X>=rect.Right || point.Y<rect.Top || point.Y>=rect.Bottom ||
            (hit!=host.HostHandle && hit!=handle && !IsChild(host.HostHandle,hit)))
        {dot.Hide();return;}
        if(!dot.IsVisible)dot.Show();
        SetWindowPos(handle,new IntPtr(-1),point.X-9,point.Y-9,18,18,0x0010|0x0040);
    }
    public void Dispose(){timer.Stop();dot.Close();handle=IntPtr.Zero;}
    [StructLayout(LayoutKind.Sequential)]private struct Point{public int X,Y;}
    [DllImport("user32.dll")]private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")]private static extern bool GetWindowRect(IntPtr hwnd,out PresentationHost.Rect rect);
    [DllImport("user32.dll")]private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")]private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]private static extern bool IsChild(IntPtr parent,IntPtr child);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]private static extern IntPtr GetWindowLongPtr(IntPtr hwnd,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")]private static extern IntPtr SetWindowLongPtr(IntPtr hwnd,int index,IntPtr value);
    [DllImport("user32.dll")]private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int cx,int cy,int flags);
}

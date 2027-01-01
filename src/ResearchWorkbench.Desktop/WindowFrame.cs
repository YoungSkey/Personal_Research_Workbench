using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Shell;

namespace ResearchWorkbench.Desktop;

// Keep the native resize and caption hit tests. Only the caption controls are interactive.
public static class WindowFrame
{
    public static readonly DependencyProperty SymbolProperty=DependencyProperty.RegisterAttached(
        "Symbol",typeof(string),typeof(WindowFrame),new PropertyMetadata("Library"));
    public static string GetSymbol(DependencyObject target)=>(string)target.GetValue(SymbolProperty);
    public static void SetSymbol(DependencyObject target,string value)=>target.SetValue(SymbolProperty,value);

    public static readonly DependencyProperty IndependentProperty=DependencyProperty.RegisterAttached(
        "Independent",typeof(bool),typeof(WindowFrame),new PropertyMetadata(false));
    public static bool GetIndependent(DependencyObject target)=>(bool)target.GetValue(IndependentProperty);
    public static void SetIndependent(DependencyObject target,bool value)=>target.SetValue(IndependentProperty,value);

    public static readonly DependencyProperty FullScreenProperty=DependencyProperty.RegisterAttached(
        "FullScreen",typeof(bool),typeof(WindowFrame),new PropertyMetadata(false));
    public static bool GetFullScreen(DependencyObject target)=>(bool)target.GetValue(FullScreenProperty);
    public static void SetFullScreen(DependencyObject target,bool value)
    {
        target.SetValue(FullScreenProperty,value);
        if(target is Window window)ConfigureChrome(window,value);
    }

    public static readonly DependencyProperty AnimateProperty=DependencyProperty.RegisterAttached(
        "Animate",typeof(bool),typeof(WindowFrame),new PropertyMetadata(true));
    public static bool GetAnimate(DependencyObject target)=>(bool)target.GetValue(AnimateProperty);
    public static void SetAnimate(DependencyObject target,bool value)=>target.SetValue(AnimateProperty,value);

    internal static bool MotionEnabled
    {
        get=>System.Windows.Application.Current.TryFindResource("UseMotion") is not false;
        set=>System.Windows.Application.Current.Resources["UseMotion"]=value && SystemParameters.ClientAreaAnimation;
    }

    private static void ConfigureChrome(Window window,bool full)
    {
        bool resize=window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;
        WindowChrome.SetWindowChrome(window,new WindowChrome
        {
            GlassFrameThickness=new Thickness(0),UseAeroCaptionButtons=false,
            CaptionHeight=full?0:resize?50:56,
            ResizeBorderThickness=new Thickness(resize && !full?6:0)
        });
    }

    internal static void Attach(Window window,string symbol,bool independent=false)
    {
        WindowCorners.Attach(window);
        SetSymbol(window,symbol);
        SetIndependent(window,independent);
        ConfigureChrome(window,false);
        window.SetResourceReference(Window.TemplateProperty,"AuxiliaryFrame");
        window.CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand,(_,_)=>window.Close()));
        if(independent)
        {
            window.CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand,(_,_)=>SystemCommands.MinimizeWindow(window)));
            window.CommandBindings.Add(new CommandBinding(SystemCommands.MaximizeWindowCommand,(_,_)=>
            {
                if(window.WindowState==WindowState.Maximized)SystemCommands.RestoreWindow(window);
                else SystemCommands.MaximizeWindow(window);
            }));
        }
        window.Loaded+=(_,_)=>
        {
            if(MotionEnabled && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast &&
                !GetFullScreen(window) && window.Template.FindName("FrameRoot",window) is FrameworkElement root)
                root.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(.55,1,TimeSpan.FromMilliseconds(160))
                    {FillBehavior=FillBehavior.Stop});
        };
    }
}

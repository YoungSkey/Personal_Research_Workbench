using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace ResearchWorkbench.Desktop;

internal static class PresentationSmoke
{
    // Opt-in, disposable fixtures only. No personal library, reader or browser.
    internal static async Task<int> RunAsync(string[] args)
    {
        string output=Path.GetFullPath("artifacts/ppt-smoke");
        Directory.CreateDirectory(output);
        string log=Path.Combine(output,"checks.txt");
        void Check(bool ok,string label)
        {
            File.AppendAllText(log,(ok?"OK ":"FAIL ")+label+Environment.NewLine);
            if(!ok)throw new InvalidOperationException(label);
        }
        async Task<JsonElement> Until(PresentationEngine engine,Func<JsonElement,bool> ready)
        {
            JsonElement state=default;
            for(int i=0;i<20;i++)
            {
                state=await engine.SendAsync(new{command="state"});
                if(ready(state))return state;
                await Task.Delay(100);
            }
            return state;
        }
        int Page(JsonElement state)=>state.GetProperty("page").GetInt32();
        try
        {
            Check(PresentationEngine.Available,"Bundled engine available");
            foreach(string name in args.Contains("--pptx-only")?new[]{"sample.pptx"}:new[]{"sample.pptx","sample.ppt"})
            {
                string file=Path.GetFullPath(Path.Combine("ppt-fixtures",name));
                Check(File.Exists(file),"Synthetic fixture "+name);
                string before=Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(file)));
                if(!args.Contains("--native-only"))
                {
                    var preview=await PresentationEngine.StartAsync(file,IntPtr.Zero,1,1);
                    await using(var inspect=preview.Engine)
                    {
                        Check(preview.State.GetProperty("count").GetInt32()==3,"Headless slide count "+name);
                        for(int i=1;i<=3;i++)
                        {
                            var state=await inspect.SendAsync(new{command="preview",page=i});
                            var path=inspect.PreviewPath(state);
                            Check(path!=null && File.Exists(path),"Static thumbnail "+name+" "+i);
                            File.Copy(path!,Path.Combine(output,name+"-"+i+".png"),true);
                        }
                    }
                }
                var host=new PresentationHost();
                var window=new Window{Title="PPT isolated smoke",Content=host,Width=640,Height=360,
                    Left=-16000,Top=-16000,WindowStartupLocation=WindowStartupLocation.Manual,
                    WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,ShowActivated=false};
                try
                {
                    window.Show();
                    PresentationDisplays.Place(new WindowInteropHelper(window).Handle,
                        new("Offscreen",new PresentationHost.Rect{Left=-16000,Top=-16000,Right=-15360,Bottom=-15640},false));
                    await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Loaded);
                    var size=host.Pixels();
                    Check(host.HostHandle!=IntPtr.Zero && size.Width>100,"Native WPF host "+name);
                    var opened=await PresentationEngine.StartAsync(file,host.HostHandle,size.Width,size.Height);
                    await using(var engine=opened.Engine)
                    {
                        Check(opened.State.GetProperty("running").GetBoolean() && Page(opened.State)==1,"Embedded running "+name);
                        Check(opened.State.GetProperty("count").GetInt32()==3,"Embedded slide count "+name);
                        await engine.SendAsync(new{command="next"});
                        await engine.SendAsync(new{command="jump",page=3});
                        Check(Page(await Until(engine,s=>Page(s)==3))==3,"Jump to last slide "+name);
                        Check((await engine.SendAsync(new{command="black"})).GetProperty("paused").GetBoolean(),"Blackout "+name);
                        Check(!(await engine.SendAsync(new{command="black"})).GetProperty("paused").GetBoolean(),"Resume "+name);
                        await engine.SendAsync(new{command="pen",enabled=true});
                        await engine.SendAsync(new{command="erase"});
                        await engine.SendAsync(new{command="pen",enabled=false});
                        Check(true,"Pen and erase commands "+name);
                        await engine.SendAsync(new{command="jump",page=2});
                        Check(Page(await Until(engine,s=>Page(s)==2))==2,"Return to page two "+name);
                        var state=await engine.SendAsync(new{command="preview",page=2});
                        Check(engine.PreviewPath(state)!=null,"Current page thumbnail while playing "+name);
                    }
                }
                finally{window.Close();}
                Check(before==Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(file))),"Original fingerprint unchanged "+name);
            }
            return 0;
        }
        catch(Exception ex)
        {
            File.AppendAllText(log,"FAIL "+ex.GetType().Name+" "+ex.Message+Environment.NewLine);
            return 1;
        }
    }
}

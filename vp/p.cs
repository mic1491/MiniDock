using System.Windows;using System.Windows.Controls;using System.Windows.Interop;using System.Windows.Media;using System.Windows.Threading;using System.IO;
class P{[STAThread]static void Main(string[] a){
 if(a[0]=="soft")RenderOptions.ProcessRenderMode=RenderMode.SoftwareOnly;
 var log=new StringWriter();var v=new MediaElement{LoadedBehavior=MediaState.Manual,ScrubbingEnabled=a[3]=="scrub"};
 var w=new Window{Width=500,Height=300,Left=100,Top=100,Topmost=true,WindowStyle=WindowStyle.None,Background=Brushes.Red,Content=v};
 v.MediaOpened+=(_,_)=>log.Write($" opened {v.NaturalVideoWidth}x{v.NaturalVideoHeight} audio={v.HasAudio}");v.MediaFailed+=(_,e)=>log.Write(" failed "+e.ErrorException.Message);
 v.Source=new Uri(a[1]);if(a[3]=="scrub")v.Position=TimeSpan.Zero;v.Play();
 var t=new DispatcherTimer{Interval=TimeSpan.FromSeconds(4)};t.Tick+=(_,_)=>{t.Stop();log.Write($" pos={v.Position.TotalSeconds:0.0} tier={RenderCapability.Tier>>16}");
  var p=w.PointToScreen(new());using var b=new System.IO.MemoryStream();File.WriteAllText(a[2],log.ToString());};t.Start();
 new Application().Run(w);}}

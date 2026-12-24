// Compiled with the application sources by smoke.ps1. Synthetic input only.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using XradiaTiff;
using IStream=System.Runtime.InteropServices.ComTypes.IStream;

[ComImport, Guid("0000000B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface TestStorage {
    void CreateStream([MarshalAs(UnmanagedType.LPWStr)]string name,int flags,int r1,int r2,out IStream stream);
    void OpenStream();
    void CreateStorage([MarshalAs(UnmanagedType.LPWStr)]string name,int flags,int r1,int r2,out TestStorage child);
}

class Smoke {
    [DllImport("ole32.dll",CharSet=CharSet.Unicode,PreserveSig=false)]
    static extern void StgCreateDocfile(string path,int flags,int reserved,out TestStorage doc);

    static void Write(TestStorage doc,string name,byte[] bytes) {
        IStream s;doc.CreateStream(name,0x12,0,0,out s);
        try{s.Write(bytes,bytes.Length,IntPtr.Zero);}finally{Marshal.ReleaseComObject(s);}
    }
    static void Make(string path,int count) {
        TestStorage doc,info,data;
        StgCreateDocfile(path,0x12,0,out doc);
        doc.CreateStorage("ImageInfo",0x12,0,0,out info);
        Write(info,"ImageWidth",BitConverter.GetBytes(64));
        Write(info,"ImageHeight",BitConverter.GetBytes(64));
        Write(info,"DataType",BitConverter.GetBytes(5));
        Write(info,"NoOfImages",BitConverter.GetBytes(count));
        Write(info,"PixelSize",BitConverter.GetBytes(0.5f));
        Marshal.ReleaseComObject(info);
        doc.CreateStorage("ImageData1",0x12,0,0,out data);
        byte[] pixels=new byte[8192];
        for(int i=1;i<=count;i++) {
            pixels[0]=(byte)i;
            Write(data,"Image"+i,pixels);
        }
        Marshal.ReleaseComObject(data);Marshal.ReleaseComObject(doc);
    }
    static MainView view;
    static T Element<T>(string name) where T:class{return (T)view.Win.FindName(name);}
    static void Check(bool ok,string label) {
        if(!ok)throw new Exception(label+" / "+Element<TextBlock>("Status").Text+" / "+Element<TextBlock>("Details").Text);
        Console.WriteLine("PASS  "+label);
    }
    static async Task WaitFor(Func<bool> test) {
        for(int i=0;i<500&&!test();i++)await Task.Delay(30);
        Check(test(),"UI ready");
    }
    static async Task Start() {
        var go=Element<Button>("Go");
        await WaitFor(()=>go.IsEnabled);
        go.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(()=>Element<Button>("Cancel").Visibility!=Visibility.Visible);
        Check(Element<TextBlock>("AllPercent").Text=="100%","whole queue settled");
    }
    static async void Test(string root) {
        try {
            string folder=Directory.CreateDirectory(Path.Combine(root,"input")).FullName;
            string sub=Directory.CreateDirectory(Path.Combine(folder,"sub")).FullName;
            string output=Path.Combine(root,"out");
            string a=Path.Combine(folder,"scan.txm"),b=Path.Combine(sub,"scan.txm");
            Make(a,3);Make(b,5);
            File.WriteAllText(Path.Combine(folder,"ignore.txrm"),"");
            File.WriteAllText(Path.Combine(folder,"ignore.txm-exm"),"");
            var target=Element<TextBox>("Output");
            target.Text=output;
            view.LoadPaths(new[]{a});
            Check(target.Text==folder,"single file resets an old output path immediately");
            await WaitFor(()=>Element<Button>("Go").IsEnabled);
            target.Text=output;
            view.LoadPaths(new[]{b});
            Check(target.Text==sub,"switching files follows the new parent");
            target.Text=output;
            await WaitFor(()=>Element<Button>("Go").IsEnabled);
            Check(target.Text==output,"manual edit during preview is preserved");
            view.LoadPaths(new[]{a});
            view.LoadPaths(new[]{b});
            await WaitFor(()=>Element<Button>("Go").IsEnabled);
            Check(target.Text==sub,"rapid reselection keeps the latest location");
            target.Text=output;
            view.LoadPaths(new[]{folder});
            Check(target.Text==folder,"folder input resets the output directory");
            await WaitFor(()=>Element<Button>("Go").IsEnabled);
            Check(Element<ListBox>("Queue").Items.Count==1,"top-level .txm filter");
            target.Text=output;
            Element<CheckBox>("Recursive").IsChecked=true;
            await WaitFor(()=>Element<Button>("Go").IsEnabled);
            Check(target.Text==output,"changing recursion preserves the manual destination");
            await Start();
            Check(Element<ListBox>("Queue").Items.Count==2,"recursive scan");
            Check(Directory.GetFiles(Path.Combine(output,"scan_TIFF"),"*.tif").Length==3,"first series");
            Check(Directory.GetFiles(Path.Combine(output,"scan_TIFF (2)"),"*.tif").Length==5,"same base name");
            string valid=Path.Combine(output,"scan_TIFF","Slice_000003.tif");
            Check(File.ReadAllBytes(valid)[512]==3,"pixel byte");
            string broken=Path.Combine(folder,"bad.txm");
            File.WriteAllBytes(broken,new byte[]{1,2,3,4});
            view.LoadPaths(new[]{b,a,broken,b});
            Check(target.Text==sub,"multiple inputs use the first selection before sorting");
            target.Text=output;
            await WaitFor(()=>Element<Button>("Go").IsEnabled);
            Check(target.Text==output,"manual edit during batch scan is preserved");
            await Start();
            Check(Element<ListBox>("Queue").Items.Count==3,"deduplication");
            Check(Element<TextBlock>("Stats").Text.Contains("失败 1"),"corrupt input");
            Check(File.Exists(Path.Combine(output,"scan_TIFF (4)","Slice_000005.tif")),"continue after failure");
            Check(File.ReadAllBytes(valid)[512]==3,"no overwrite");
            Check(Directory.GetFiles(output,"SlicePort_*.txt").Length==2,"reports");
        }catch(Exception e){Console.Error.WriteLine(e);Environment.ExitCode=1;}
        finally{Application.Current.Shutdown(Environment.ExitCode);}
    }
    [STAThread]static void Main(string[] args) {
        var app=new Application();view=new MainView(null);
        view.Win.WindowStartupLocation=WindowStartupLocation.Manual;
        view.Win.Left=view.Win.Top=-8000;view.Win.ShowInTaskbar=false;view.Win.ShowActivated=false;
        view.Win.Loaded+=delegate{Test(args[0]);};
        app.Run(view.Win);
    }
}

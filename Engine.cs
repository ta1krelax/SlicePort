using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace XradiaTiff {
    [StructLayout(LayoutKind.Sequential)]
    struct Hardware {
        public const long MB=1048576;
        public uint Length,Load;
        public long Total,Free,Commit,AvailableCommit,Virtual,AvailableVirtual,Extended;
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GlobalMemoryStatusEx(ref Hardware s);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool GetDiskFreeSpaceEx(string dir,out long free,out long total,out long allFree);
        public static Hardware Get() {
            var x=new Hardware{Length=64};
            if(!GlobalMemoryStatusEx(ref x))throw new Win32Exception();
            return x;
        }
        public long Usable { get {return Math.Min(Free,AvailableCommit);} }
        public long Floor { get {return Math.Min(512*MB,Math.Max(192*MB,Total/16));} }
        public bool Critical { get {return Free<Floor || AvailableCommit<256*MB;} }
        public int Limit(int block) {
            long headroom=Math.Min(Free-Floor,AvailableCommit-256*MB);
            long budget=Math.Min(Math.Min(Total/32,128*MB),Math.Max(0,headroom)/16);
            int cpu=Environment.ProcessorCount;
            int depth=cpu>=8?12:cpu>=4?8:cpu>=2?4:2;
            if(Load>=85)depth=Math.Min(3,depth);
            return (int)Math.Max(1,Math.Min(depth,budget/block));
        }
        public static string Size(long n) {
            if(n>=1024*MB)return (n/(1024.0*MB)).ToString("0.00")+" GiB";
            if(n>=MB)return (n/(double)MB).ToString("0.#")+" MiB";
            return (n/1024.0).ToString("0.#")+" KiB";
        }
        public static void CheckDisk(string dir,long need) {
            long free,total,allFree;
            if(!GetDiskFreeSpaceEx(dir,out free,out total,out allFree))throw new Win32Exception();
            if(free<need+Math.Min(128*MB,total/100))throw new IOException("输出盘空间不足。剩余 "+Size(free)+"，本次还需约 "+Size(need)+"，另需保留少量空闲空间。");
        }
    }

    sealed class Job : IDisposable {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool CreateDirectory(string path,IntPtr attributes);
        readonly BlockingCollection<Block> ready=new BlockingCollection<Block>(16);
        readonly BlockingCollection<Block> spare=new BlockingCollection<Block>();
        readonly ManualResetEventSlim gate=new ManualResetEventSlim(true);
        readonly CancellationTokenSource stop=new CancellationTokenSource();
        readonly Stopwatch check=Stopwatch.StartNew();
        readonly string parent;
        readonly int chunk;
        int allocated;
        public readonly Volume Source;
        public readonly Tiff Plan;
        public volatile bool MemoryWait,Writing;
        public volatile int Done,Depth;
        public volatile string Folder;
        public long BytesWritten;
        public string BufferText {get{return Hardware.Size((long)Depth*chunk);}}
        public bool Paused {get{return !gate.IsSet;}}
        public bool Cancelled {get{return stop.IsCancellationRequested;}}
        public void Pause(bool pause){if(pause)gate.Reset();else gate.Set();}
        public void Cancel(){stop.Cancel();gate.Set();}
        class Block {
            public byte[] Data;
            public int Number,Size;
            public bool First,Last;
        }
        public static string OutputPath(string dir) {
            dir=dir.Trim().Trim('"');
            if(!(dir.StartsWith(@"\\")||(dir.Length>=3&&dir[1]==':'&&(dir[2]=='\\'||dir[2]=='/'))))
                throw new ArgumentException("请填写完整的输出文件夹路径。");
            return Path.GetFullPath(dir);
        }
        public Job(Volume v,Tiff plan,string dir) {
            Source=v;Plan=plan;
            parent=OutputPath(dir);
            var hw=Hardware.Get();
            chunk=Math.Min(v.Bytes,(int)((hw.Total<4*1024*Hardware.MB||hw.Usable<1024*Hardware.MB?2:8)*Hardware.MB));
            Depth=hw.Limit(chunk);
        }
        void PrepareFolder() {
            Directory.CreateDirectory(parent);
            Hardware.CheckDisk(parent,Plan.Size+(!Plan.Stack?4096L*Plan.Count:0));
            string stem=Path.GetFileNameWithoutExtension(Source.PathName);
            string label=stem+(Source.Ext==".txrm"?"_Projections":"")+"_TIFF";
            if(Plan.Big) {
                try {
                    var drive=new DriveInfo(Path.GetPathRoot(parent));
                    if(drive.DriveFormat.StartsWith("FAT",StringComparison.OrdinalIgnoreCase))
                        throw new NotSupportedException("此磁盘不支持超过 4 GiB 的单文件，请选 TIFF 序列或更换磁盘。");
                }catch(ArgumentException){}catch(IOException){}
            }
            for(int i=1;i<=9999;i++) {
                string candidate=Path.Combine(parent,label+(i==1?"":" ("+i+")"));
                if(candidate.Length>231)throw new PathTooLongException("输出路径过长，请选择更短的目录或缩短源文件名。");
                if(CreateDirectory(candidate,IntPtr.Zero)){Folder=candidate;return;}
                int code=Marshal.GetLastWin32Error();
                if(code!=183&&code!=80)throw new Win32Exception(code);
            }
            throw new IOException("同名文件夹过多，请换一个输出位置。");
        }
        // Only the producer allocates. A block stays in use until the writer returns it.
        Block Take() {
            var token=stop.Token;
            while(true) {
                token.ThrowIfCancellationRequested();
                gate.Wait(token);
                if(check.ElapsedMilliseconds>=250||allocated==0||MemoryWait) {
                    check.Restart();
                    var hw=Hardware.Get();
                    MemoryWait=hw.Critical||(MemoryWait&&(hw.Free<hw.Floor+96*Hardware.MB||hw.AvailableCommit<320*Hardware.MB));
                    Depth=MemoryWait?0:hw.Limit(chunk);
                }
                Block b;
                if(allocated>Depth) {
                    int dropped=0;
                    while(allocated>Depth&&spare.TryTake(out b)){
                        b.Data=null;allocated--;dropped++;
                    }
                    if(dropped>0&&MemoryWait) GC.Collect(2,GCCollectionMode.Optimized,false);
                    if(allocated>Depth) {token.WaitHandle.WaitOne(25);continue;}
                }
                if(MemoryWait){token.WaitHandle.WaitOne(450);continue;}
                if(spare.TryTake(out b))return b;
                if(allocated<Depth) {
                    allocated++;
                    return new Block {Data=new byte[chunk]};
                }
                if(spare.TryTake(out b,80,token))return b;
            }
        }
        void Produce(Doc root) {
            var token=stop.Token;
            int i=Plan.First;
            while(i<=Plan.Last) {
                token.ThrowIfCancellationRequested();
                int end=Math.Min(Plan.Last,((i-1)/100+1)*100);
                using(var group=root.Open(Volume.Group(i))) {
                    for(;i<=end;i++) {
                        token.ThrowIfCancellationRequested();
                        var s=Source.Image(group,i);
                        try {
                            for(int pos=0;pos<Source.Bytes;) {
                                var b=Take();
                                b.Number=i;b.First=pos==0;
                                b.Size=Math.Min(chunk,Source.Bytes-pos);
                                Doc.Read(s,b.Data,b.Size);
                                pos+=b.Size;b.Last=pos==Source.Bytes;
                                ready.Add(b,token);
                            }
                        } finally {Marshal.ReleaseComObject(s);}
                    }
                }
            }
        }
        void Consume() {
            var token=stop.Token;
            var disk=Stopwatch.StartNew();
            string temp=null,final=null;
            FileStream file=null;
            try {
                foreach(var b in ready.GetConsumingEnumerable(token)) {
                    gate.Wait(token);
                    if(disk.ElapsedMilliseconds>2000) {
                        Hardware.CheckDisk(Folder,Plan.Size-Interlocked.Read(ref BytesWritten));
                        disk.Restart();
                    }
                    if(file==null) {
                        string name=Plan.Stack?"Stack.tif":(Source.Ext==".txrm"?"Projection_":"Slice_")+b.Number.ToString("D6")+".tif";
                        final=Path.Combine(Folder,name);
                        string path=final+".part";
                        file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,32768,FileOptions.SequentialScan);
                        temp=path;
                    }
                    if(b.First)Plan.StartPage(file,b.Number);
                    file.Write(b.Data,0,b.Size);
                    Interlocked.Add(ref BytesWritten,b.Size);
                    if(b.Last) {
                        Plan.FinishPage(file);
                        if(!Plan.Stack||b.Number==Plan.Last) {
                            file.Dispose();file=null;
                            token.ThrowIfCancellationRequested();
                            File.Move(temp,final); temp=null;
                        }
                        Done=b.Number-Plan.First+1;
                    }
                    spare.Add(b);
                }
            } catch {Cancel();throw;}
            finally {
                try {if(file!=null)file.Dispose();}
                finally {if(temp!=null){try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}}
            }
        }
        void Report(bool complete) {
            int saved=Plan.Stack&&Done<Plan.Count?0:Done;
            using(var f=new FileStream(Path.Combine(Folder,"Info.txt"),FileMode.CreateNew,FileAccess.Write))
            using(var w=new StreamWriter(f,Encoding.UTF8)) w.Write(Plan.Summary(saved,complete));
        }
        public void Run() {
            using(var root=new Doc(Source.PathName)) {
                Source.Recheck(root);stop.Token.ThrowIfCancellationRequested();
                PrepareFolder();
                Writing=true;
                Exception failure=null;
                var writer=Task.Factory.StartNew(Consume,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
                try { Produce(root); }
                catch(Exception e){failure=e;Cancel();}
                finally {ready.CompleteAdding();}
                try {writer.GetAwaiter().GetResult();}
                catch(Exception e){if(failure==null||failure is OperationCanceledException)failure=e;}
                Writing=false;
                if(failure!=null||Done!=Plan.Count) {
                    try{Report(false);}catch{}
                    throw failure??new IOException("输出未完成。");
                }
                Report(true);
            }
        }
        public void Dispose(){
            Block b;
            while(spare.TryTake(out b))b.Data=null;
            while(ready.TryTake(out b))b.Data=null;
            gate.Dispose();stop.Dispose();ready.Dispose();spare.Dispose();
        }
    }
}

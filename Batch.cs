using System;
using System.IO;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;

namespace XradiaTiff {
    sealed class QueueItem : INotifyPropertyChanged {
        public int Index;
        public string FilePath, ReadError, Error, Folder;
        public Volume Source;
        public string Number { get { return Index.ToString("D2"); } }
        public string Name { get { return Path.GetFileName(FilePath); } }
        public long Weight { get { return Source==null?0:(long)Source.Count*Source.Bytes; } }
        public string Label { get; private set; }
        public string Ink { get; private set; }
        public string Tint { get; private set; }
        public string Tip {
            get {
                return FilePath+(Folder==null?"":"\n→ "+Folder)+(Error==null?"":"\n"+Error);
            }
        }
        public string Meta {
            get {
                if(Error!=null)return Error;
                if(Folder!=null)return Path.GetFileName(Folder);
                return Source.Kind+"  ·  "+Source.Count+" "+Source.Unit+"  ·  "+Hardware.Size(Weight);
            }
        }
        public event PropertyChangedEventHandler PropertyChanged;
        public void Set(string label,string error=null,string folder=null,bool active=false) {
            Label=label; Error=error; Folder=folder;
            Tint=error!=null?"#FFF4E8":active?"#E7F7F3":"Transparent";
            Ink=error!=null?"#97440C":active||label=="已完成"?"#006E60":"#637A8D";
            if(PropertyChanged!=null)PropertyChanged(this,new PropertyChangedEventArgs(""));
        }
        public void Reset(){ Set(ReadError==null?"等待中":"读取失败",ReadError); }
    }
    sealed class Batch {
        public readonly List<QueueItem> Items=new List<QueueItem>();
        public string DefaultRoot;
        public int SkippedDirs,Invalid,Raw;
        public long Total,Images,Required;
        public bool Ready;
        public int Valid { get { return Items.Count-Invalid; } }

        // Only explicitly selected files may be TXRM or XRM. Directory discovery
        // matches exact .txm extensions and does not follow directory junctions.
        static void Discover(string root,bool recurse,HashSet<string> files,HashSet<string> visited,
                             Batch group,CancellationToken token) {
            var pending=new Stack<string>();pending.Push(root);
            while(pending.Count>0) {
                token.ThrowIfCancellationRequested();
                var dir=pending.Pop();
                if(!visited.Add(dir))continue;
                try {
                    foreach(string file in Directory.EnumerateFiles(dir,"*.txm")) {
                        token.ThrowIfCancellationRequested();
                        if(String.Equals(Path.GetExtension(file),".txm",StringComparison.OrdinalIgnoreCase))files.Add(file);
                    }
                    if(!recurse)continue;
                    foreach(var child in new DirectoryInfo(dir).EnumerateDirectories()) {
                        token.ThrowIfCancellationRequested();
                        if((child.Attributes&FileAttributes.ReparsePoint)==0)pending.Push(child.FullName);
                    }
                }catch(UnauthorizedAccessException){group.SkippedDirs++;}
                 catch(IOException){group.SkippedDirs++;}
            }
        }
        public void Scan(string[] inputs,bool recurse,CancellationToken token,Action<string> report) {
            var files=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var value in inputs) {
                token.ThrowIfCancellationRequested();
                string p=Path.GetFullPath(value);
                bool dir=Directory.Exists(p);
                if(DefaultRoot==null)DefaultRoot=dir?p:Path.GetDirectoryName(p);
                if(dir)Discover(p,recurse,files,visited,this,token);
                else files.Add(p);
            }
            var throttle=Stopwatch.StartNew();
            foreach(var file in files.OrderBy(s=>s,StringComparer.OrdinalIgnoreCase)) {
                token.ThrowIfCancellationRequested();
                if(Items.Count==0||throttle.ElapsedMilliseconds>120) {
                    report("正在检查文件  "+(Items.Count+1)+" / "+files.Count+"  ·  "+Path.GetFileName(file));
                    throttle.Restart();
                }
                var entry=new QueueItem { FilePath=file,Index=Items.Count+1 };
                try {
                    using(var doc=new Doc(file)) entry.Source=Volume.Read(doc,file);
                } catch(Exception ex) {
                    Invalid++;entry.ReadError=ex.Message;entry.Source=null;
                }
                if(entry.Source!=null) {
                    Total=checked(Total+entry.Weight);
                    Images+=entry.Source.Count;
                    if(entry.Source.Ext==".txrm")Raw++;
                }
                entry.Reset();Items.Add(entry);
            }
            token.ThrowIfCancellationRequested();
        }
        public long Estimate(bool stack) {
            long sum=0;
            foreach(var f in Items)if(f.Source!=null) {
                var plan=new Tiff(f.Source,1,f.Source.Count,stack);
                sum=checked(sum+plan.Size);
            }
            Required=checked(sum+(stack?Valid:Images)*4096L+Valid*4096L);
            return sum;
        }
        public string WriteLog(string root) {
            string name="SlicePort_"+DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")+".txt";
            using(var file=new FileStream(Path.Combine(root,name),FileMode.CreateNew,FileAccess.Write))
            using(var w=new StreamWriter(file,Encoding.UTF8)) {
                w.WriteLine("SlicePort 1.1  |  批量转换记录");
                if(SkippedDirs!=0)w.WriteLine("扫描时无法访问的目录数 = "+SkippedDirs);
                foreach(var item in Items) {
                    w.WriteLine();
                    w.WriteLine("[{0}] {1}    {2}",item.Number,item.Label,item.FilePath);
                    if(item.Folder!=null)w.WriteLine("    输出    "+item.Folder);
                    if(item.Error!=null)w.WriteLine("    提示    "+item.Error);
                }
            }
            return name;
        }
    }
}

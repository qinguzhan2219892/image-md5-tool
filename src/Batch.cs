using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ImageCopy {
    internal sealed class Item {
        internal readonly string FilePath, Root, RelativeDir, Name;
        internal readonly long Size;
        FileStream pasted;
        internal bool FromClipboard {get{return pasted!=null;}}
        internal Item(FileInfo info, string root, string relativeDir, FileStream pasteOwner=null) {
            Name=info.Name;FilePath=Files.Plain(info.FullName);Size=info.Length;Root=root;RelativeDir=relativeDir;
            pasted=pasteOwner;
        }
        internal void Release() {
            if(pasted!=null){pasted.Dispose();pasted=null;}
        }
        internal string Destination(string custom) {
            if(String.IsNullOrEmpty(custom) && RelativeDir.Length==0 && Files.Names.Equals(Path.GetFileName(Root),Files.DefaultFolder))
                return Root;
            string folder=String.IsNullOrEmpty(custom)?Path.Combine(Root,Files.DefaultFolder):custom;
            return RelativeDir.Length==0?folder:Path.Combine(folder,RelativeDir);
        }
    }
    internal sealed class Import {
        internal readonly List<Item> Found=new List<Item>();
        internal bool ContainsDirectory;
        internal int Repeats,Ignored,Skipped,Errors;
        internal string FirstError;
        internal void Error(Exception e) {
            if(FirstError==null)FirstError=Files.Reason(e);
            Errors++;
        }
    }
    internal sealed class Outcome {
        internal string Old, Current, Destination, Kind;
    }
    internal static class Files {
        internal const string DefaultFolder="MD5副本";
        internal static readonly StringComparer Names=StringComparer.OrdinalIgnoreCase;
        // Use fully qualified paths for I/O. The user sees ordinary paths in the UI and CSV.
        internal static string Plain(string path) {
            if(path.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase))return @"\\"+path.Substring(8);
            if(path.StartsWith(@"\\?\",StringComparison.Ordinal) && path.Length>=7 && path[5]==':')return path.Substring(4);
            return path;
        }
        internal static string ForIO(string path) {
            if(path.StartsWith(@"\\?\",StringComparison.Ordinal))return path;
            string full=Path.GetFullPath(path);
            if(full.StartsWith(@"\\.\",StringComparison.Ordinal))throw new IOException("该路径不是普通文件路径。");
            if(full.StartsWith(@"\\",StringComparison.Ordinal))return @"\\?\UNC\"+full.Substring(2);
            if(full.Length>=3 && full[1]==':' && full[2]=='\\')return @"\\?\"+full;
            return full;
        }
        internal static string Reason(Exception error) {
            if(error is UnauthorizedAccessException) return "没有读写权限，请检查文件和保存位置。";
            if(error is PathTooLongException) return "路径太长，请改用较短的保存位置。";
            if(error is FileNotFoundException || error is DirectoryNotFoundException)return "找不到文件或文件夹，可能已被移动。";
            if(error is EndOfStreamException)return "图片数据不完整。";
            if(error is IOException) {
                int hr=error.HResult&0xffff;
                if(hr==32 || hr==33)return "文件正在被其他程序占用。";
                if(hr==112 || hr==39)return "保存位置的空间不足。";
            }
            return error.Message.Replace('\r',' ').Replace('\n',' ').Trim();
        }
        static string NormalizeDir(string raw) {
            string dir=Plain(Path.GetFullPath(raw));
            string root=Path.GetPathRoot(dir);
            return dir.Length==root.Length ? dir : dir.TrimEnd('\\','/');
        }
        static void AddFile(string name,string root,string rel,HashSet<string> used,Import result,bool explicitItem,Action<int> progress) {
            try {
                if(!ImageFormats.Supported(name)){if(explicitItem)result.Ignored++;return;}
                var info=new FileInfo(ForIO(name));
                if(used.Contains(Plain(info.FullName))) { result.Repeats++;return; }
                if((info.Attributes & FileAttributes.Directory)!=0) return;
                var entry=new Item(info,root,rel);
                if(used.Add(entry.FilePath))result.Found.Add(entry);
                if(progress!=null && (result.Found.Count&255)==0)progress(result.Found.Count);
            } catch(Exception e) {
                if(e is OperationCanceledException)throw;
                result.Error(e);
            }
        }
        internal static Import Find(IEnumerable<string> paths, IEnumerable<string> existing, string custom, bool recursive, CancellationToken cancel,Action<int> progress) {
            var result=new Import();
            var used=new HashSet<string>(existing,Names);
            var visited=new HashSet<string>(Names);
            string skip=String.IsNullOrEmpty(custom)?null:NormalizeDir(custom);
            foreach(string input in paths) {
                cancel.ThrowIfCancellationRequested();
                try {
                    string path=Plain(Path.GetFullPath(input));
                    if((File.GetAttributes(ForIO(path))&FileAttributes.Directory)==0) {
                        AddFile(path,Path.GetDirectoryName(path),"",used,result,true,progress);continue;
                    }
                    result.ContainsDirectory=true;
                    string root=NormalizeDir(path);
                    var todo=new Stack<string>();todo.Push(root);
                    while(todo.Count!=0) {
                        cancel.ThrowIfCancellationRequested();
                        string current=todo.Pop();
                        if(!visited.Add(current))continue;
                        string rel=current.Substring(root.Length).TrimStart('\\','/');
                        try {
                            foreach(string filename in Directory.EnumerateFiles(ForIO(current))) {
                                cancel.ThrowIfCancellationRequested();
                                AddFile(filename,root,rel,used,result,false,progress);
                            }
                            if(!recursive)continue;
                            var dirs=new List<string>();
                            foreach(string ioChild in Directory.EnumerateDirectories(ForIO(current))) {
                                string child=Plain(ioChild);
                                cancel.ThrowIfCancellationRequested();
                                string leaf=Path.GetFileName(child);
                                if(Names.Equals(leaf,DefaultFolder) || Names.Equals(child,skip)) {result.Skipped++;continue;}
                                try {
                                    var attr=File.GetAttributes(ioChild);
                                    if((attr&FileAttributes.ReparsePoint)!=0 || (attr&FileAttributes.System)!=0){result.Skipped++;continue;}
                                    dirs.Add(child);
                                } catch(Exception e){result.Error(e);}
                            }
                            dirs.Sort(Names);
                            for(int i=dirs.Count-1;i>=0;i--)todo.Push(dirs[i]);
                        } catch(OperationCanceledException){throw;}
                        catch(Exception e){result.Error(e);}
                    }
                } catch(OperationCanceledException){throw;}
                catch(Exception e){result.Error(e);}
            }
            return result;
        }
        internal static string Hex(byte[] hash) {
            return BitConverter.ToString(hash).Replace("-","").ToLowerInvariant();
        }
        internal static string ReadHash(Stream stream,byte[] buffer,CancellationToken stop) {
            using(var hash=MD5.Create()) {
                for(;;) {
                    stop.ThrowIfCancellationRequested();
                    int count=stream.Read(buffer,0,buffer.Length);
                    if(count==0)break;
                    hash.TransformBlock(buffer,0,count,buffer,0);
                }
                hash.TransformFinalBlock(buffer,0,0);return Hex(hash.Hash);
            }
        }
        internal static string ReadHash(string filename, byte[] buffer,CancellationToken cancel) {
            using(var input=new FileStream(ForIO(filename),FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,4096,FileOptions.SequentialScan)) {
                return ReadHash(input,buffer,cancel);
            }
        }
        static void Transfer(FileStream source, FileStream target, long length, MD5 old, byte[] buffer, CancellationToken stop,Action<long> progress) {
            while(length>0) {
                stop.ThrowIfCancellationRequested();
                int read=source.Read(buffer,0,(int)Math.Min(buffer.Length,length));
                if(read<=0)throw new EndOfStreamException();
                old.TransformBlock(buffer,0,read,buffer,0);
                if(target!=null)target.Write(buffer,0,read);
                length-=read;
                if(progress!=null)progress(source.Position);
            }
        }
        static string MoveNew(string temp,string folder,string filename,CancellationToken stop) {
            string stem=Path.GetFileNameWithoutExtension(filename),ext=Path.GetExtension(filename);
            // File.Move never replaces an existing destination. A competing writer can only cause a retry.
            for(int n=1;;n++) {
                stop.ThrowIfCancellationRequested();
                string suffix=n==1?"":" ("+n.ToString()+")";
                int len=Math.Min(stem.Length,255-suffix.Length-ext.Length);
                if(len>0 && char.IsHighSurrogate(stem[len-1]))len--;
                string path=ForIO(Path.Combine(folder,stem.Substring(0,len)+suffix+ext));
                if(File.Exists(path)||Directory.Exists(path))continue;
                try {File.Move(temp,path);return Plain(path);}
                catch(IOException e) {
                    int code=e.HResult&0xffff;
                    if(code!=80 && code!=183 && !File.Exists(path) && !Directory.Exists(path))throw;
                }
            }
        }
        internal static Outcome WriteCopy(Item item, string customFolder, byte[] buffer,CancellationToken stop,Action<long> progress) {
            string dir=ForIO(item.Destination(customFolder));
            string tmp=null;
            bool created=false;
            try {
                stop.ThrowIfCancellationRequested();
                using(var input=new FileStream(ForIO(item.FilePath),FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,4096,FileOptions.SequentialScan)) {
                    Plan plan=ImageFormats.Inspect(input,buffer,stop);
                    long planned=plan.Check(input.Length);
                    string fileName=ImageFormats.OutputName(item.Name,plan);
                    stop.ThrowIfCancellationRequested();
                    Directory.CreateDirectory(dir);
                    tmp=Path.Combine(dir,".ic-"+Guid.NewGuid().ToString("N")+".tmp");
                    var result=new Outcome();
                    result.Kind=plan.Kind;
                    using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.SequentialScan)) {
                        created=true;
                        input.Position=0;
                        using(var old=MD5.Create()) {
                            foreach(Change change in plan.Changes) {
                                Transfer(input,output,change.Position-input.Position,old,buffer,stop,progress);
                                Transfer(input,null,change.Remove,old,buffer,stop,progress);
                                output.Write(change.Data,0,change.Data.Length);
                            }
                            Transfer(input,output,input.Length-input.Position,old,buffer,stop,progress);
                            old.TransformFinalBlock(buffer,0,0);
                            result.Old=Hex(old.Hash);
                        }
                        output.Flush();
                        if(output.Length!=planned)throw new IOException("写入的文件长度与预计不符。");
                        stop.ThrowIfCancellationRequested();
                        output.Position=0;
                        result.Current=ReadHash(output,buffer,stop);
                        if(result.Current==result.Old)throw new InvalidDataException("新旧 MD5 相同，已放弃该副本。");
                    }
                    stop.ThrowIfCancellationRequested();
                    result.Destination=MoveNew(tmp,dir,fileName,stop);
                    created=false;
                    return result;
                }
            } finally {
                if(created && tmp!=null) {
                    try{File.Delete(tmp);}catch(IOException){}catch(UnauthorizedAccessException){}
                }
            }
        }
        internal static string SizeString(long length) {
            if(length<1024)return length+" B";
            string[] u={"KB","MB","GB","TB","PB"};
            double x=length/1024.0;int i=0;
            while(x>=1024 && i<u.Length-1){x/=1024;i++;}
            return x.ToString(x<10 ? "0.##" : "0.#",System.Globalization.CultureInfo.InvariantCulture)+" "+u[i];
        }
        internal static string Cell(string text) {
            if(String.IsNullOrEmpty(text))return "\"\"";
            if("=+-@\t\r\n".IndexOf(text[0])>=0)text="'"+text;
            return "\""+text.Replace("\"","\"\"")+"\"";
        }
    }
}

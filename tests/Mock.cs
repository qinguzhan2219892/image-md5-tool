using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ImageCopy {
    internal static class TestClipboard {
        static Dictionary<uint,IntPtr> values=new Dictionary<uint,IntPtr>();
        static uint serial=1;
        static string text="";
        static bool opened=false;
        [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr handle);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags,UIntPtr size);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr handle);
        [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr handle);
        [DllImport("kernel32.dll")] static extern UIntPtr GlobalSize(IntPtr handle);
        [DllImport("gdi32.dll")] static extern IntPtr CreateBitmap(int width,int height,uint planes,uint bits,byte[] image);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        internal static uint RegisterClipboardFormat(string name){return name=="PNG"?49161u:49162u;}
        internal static bool EmptyClipboard(){
            foreach(var item in values)if(item.Key==2)DeleteObject(item.Value);else GlobalFree(item.Value);
            values.Clear();text="";serial++;return true;
        }
        internal static bool OpenClipboard(IntPtr window){if(opened||window==IntPtr.Zero)throw new Exception("owner/open");opened=true;return true;}
        internal static bool CloseClipboard(){if(!opened)throw new Exception("Close without open");opened=false;return true;}
        internal static bool IsClipboardFormatAvailable(uint key){return values.ContainsKey(key);}
        internal static IntPtr GetClipboardData(uint key){return values.ContainsKey(key)?values[key]:IntPtr.Zero;}
        internal static IntPtr SetClipboardData(uint key,IntPtr memory){values.Add(key,memory);serial++;return memory;}
        internal static uint GetClipboardSequenceNumber(){return serial;}
        static void PutBytes(uint format,byte[] payload){
            IntPtr h=GlobalAlloc(0x42,(UIntPtr)(uint)payload.Length);var p=GlobalLock(h);
            Marshal.Copy(payload,0,p,payload.Length);GlobalUnlock(h);
            SetClipboardData(format,h);
        }
        static byte[] GetBytes(uint key){
            var h=GetClipboardData(key);if(h==IntPtr.Zero)return null;
            byte[] bytes=new byte[(int)GlobalSize(h).ToUInt64()];
            var p=GlobalLock(h);Marshal.Copy(p,bytes,0,bytes.Length);GlobalUnlock(h);return bytes;
        }
        internal static void SetImage(BitmapSource image) {
            EmptyClipboard();
            int w=image.PixelWidth,h=image.PixelHeight;
            byte[] data=new byte[w*h*4];
            image.CopyPixels(data,w*4,0);
            IntPtr handle=CreateBitmap(w,h,1,32,data);
            if(handle==IntPtr.Zero)throw new Exception("CreateBitmap");
            SetClipboardData(2,handle);
        }
        internal static BitmapSource GetImage(){
            var data=GetBytes(8);if(data==null)return null;
            using(var ms=new MemoryStream())using(var bw=new BinaryWriter(ms)){
                bw.Write((ushort)0x4d42);bw.Write(14+data.Length);bw.Write(0);bw.Write(54);bw.Write(data);
                bw.Flush();ms.Position=0;
                return BitmapFrame.Create(ms,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
            }
        }
        internal static void SetText(string value){EmptyClipboard();text=value;}
        internal static string GetText(){return text;}
        internal static void SetFileDropList(StringCollection files) {
            EmptyClipboard();
            using(var ms=new MemoryStream())using(var bw=new BinaryWriter(ms)){
                bw.Write(20);bw.Write(0L);bw.Write(0);bw.Write(1);
                foreach(string file in files)bw.Write(Encoding.Unicode.GetBytes(file+"\0"));
                bw.Write((ushort)0);PutBytes(15,ms.ToArray());
            }
        }
        internal static StringCollection GetFileDropList(){
            var set=new StringCollection();var raw=GetBytes(15);
            if(raw==null)return set;
            if(BitConverter.ToInt32(raw,16)!=1 || BitConverter.ToInt32(raw,0)!=20)throw new Exception("Invalid DROPFILES");
            set.AddRange(Encoding.Unicode.GetString(raw,20,raw.Length-20).Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries));return set;
        }
        internal static object GetData(string format){
            byte[] b=GetBytes(RegisterClipboardFormat(format));return b==null?null:new MemoryStream(b);
        }
        internal static void SetDataObject(DataObject o,bool keep){
            EmptyClipboard();PutBytes(RegisterClipboardFormat("PNG"),((MemoryStream)o.GetData("PNG")).ToArray());
        }
    }
}

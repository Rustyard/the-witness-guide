using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace IslandGuide {
public sealed class Item {
    public int id, group, owner; public float[][] surface, code; public int[][] solutions; public string tip;
    public string kind,name,area,zh,viewSource;
    public string Title{get{return String.IsNullOrEmpty(zh)?name:zh;}}
    public float[] pos,view;
    public int[] points;
    public float[][] pointPos;
    public string[] condition;
    public bool recorded,plateRoute,variable;public float[][][] floorRoutes;
    public float[][][] routes;
    public int[][][] nodes;
}
public static class Catalog {
    public static Item[] Load() {
        var asm=typeof(Catalog).Assembly;
        using(var s=asm.GetManifestResourceStream("IslandCatalog"))
        using(var r=new StreamReader(s)){
            return new JavaScriptSerializer{MaxJsonLength=30000000}.Deserialize<Item[]>(r.ReadToEnd());
        }
    }
}
public struct V {
    public double X,Y,Z;
    public V(double x,double y,double z){X=x;Y=y;Z=z;}
    public static V operator +(V a,V b){return new V(a.X+b.X,a.Y+b.Y,a.Z+b.Z);}
    public static V operator -(V a,V b){return new V(a.X-b.X,a.Y-b.Y,a.Z-b.Z);}
    public static V operator *(V a,double s){return new V(a.X*s,a.Y*s,a.Z*s);}
    public double Dot(V b){return X*b.X+Y*b.Y+Z*b.Z;}
    public V Cross(V b){return new V(Y*b.Z-Z*b.Y,Z*b.X-X*b.Z,X*b.Y-Y*b.X);}
    public double Length{get{return Math.Sqrt(Dot(this));}}
    public static V At(float[] p,int i=0){return new V(p[i],p[i+1],p[i+2]);}
    public static V From(byte[] b,int off){return new V(BitConverter.ToSingle(b,off),BitConverter.ToSingle(b,off+4),BitConverter.ToSingle(b,off+8));}
    public override string ToString(){return String.Format("({0:F3},{1:F3},{2:F3})",X,Y,Z);}
}
public struct Pose {
    public V Pos,U; public double W,Scale;
    public V Rotate(V v){return v+U.Cross(U.Cross(v)+v*W)*2;}
    public V Apply(V local){return Pos+Rotate(local)*Scale;}
}
public struct Camera {
    public V Eye,Corner,H,Vt;
    // Solve the ray/near-plane intersection in the game's own cursor-ray basis.
    public bool Project(V world,Size size,out PointF result){
        result=new PointF(); V normal=H.Cross(Vt); V ray=world-Eye;
        double denom=ray.Dot(normal);
        if(Math.Abs(denom)<1e-9) return false;
        double t=(Corner-Eye).Dot(normal)/denom;
        if(!(t>0))return false;
        V hit=Eye+ray*t-Corner;
        double norm=normal.Dot(normal);
        double u=hit.Cross(Vt).Dot(normal)/norm, v=H.Cross(hit).Dot(normal)/norm;
        if(!(Math.Abs(u)<16 && Math.Abs(v)<16))return false;
        result=new PointF((float)(u*size.Width),(float)((1-v)*size.Height));return true;
    }
}
public sealed class Game:IDisposable {
    [DllImport("kernel32",SetLastError=true)] static extern IntPtr OpenProcess(int access,bool inherit,int pid);
    [DllImport("kernel32",SetLastError=true)] static extern bool ReadProcessMemory(IntPtr h,IntPtr a,byte[] buf,IntPtr size,out IntPtr count);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    const string Fingerprint="8D672D444DF6A6DF7130F25A517BDAB1AF92731FE2138DC5B324D519561D55A5";
    public Process Process; public long Base; IntPtr handle;
    public long Table,Manager,Gesture; public int Generation{get;private set;}
    public int Active {get;private set;}
    public static Game Open(Process p) {
        var m=p.MainModule; using(var file=File.OpenRead(m.FileName)) using(var hash=SHA256.Create()){
            if(BitConverter.ToString(hash.ComputeHash(file)).Replace("-","")!=Fingerprint)
                throw new NotSupportedException("游戏版本不匹配，支持 Steam 64 位构建 11370412。");
        }
        IntPtr h=OpenProcess(0x10|0x1000,false,p.Id);
        if(h==IntPtr.Zero)throw new IOException("无法只读连接游戏。");
        return new Game{Process=p,Base=m.BaseAddress.ToInt64(),handle=h,Active=-1};
    }
    public void Dispose(){if(handle!=IntPtr.Zero){CloseHandle(handle);handle=IntPtr.Zero;}if(Process!=null)Process.Dispose();}
    public byte[] Bytes(long at,int n){
        if(at<65536 || n<0 || n>655360)throw new IOException("游戏正在切换场景。");
        byte[] buf=new byte[n]; IntPtr got;
        if(n>0 && (!ReadProcessMemory(handle,(IntPtr)at,buf,(IntPtr)n,out got)||got.ToInt64()!=n))throw new IOException("游戏数据暂不可读。");
        return buf;
    }
    public long Ptr(long a){return BitConverter.ToInt64(Bytes(a,8),0);}
    public int Int(long a){return BitConverter.ToInt32(Bytes(a,4),0);}
    public float Float(long a){return BitConverter.ToSingle(Bytes(a,4),0);}
    public void Refresh(){
        Manager=Ptr(Base+0x62d0a0);Gesture=Ptr(Base+0x62d4d0);
        if(Int(Manager+0x10)<400000||Bytes(Manager+0x1a8,1)[0]!=0)throw new IOException("正在读档，稍后自动同步。");
        Generation=Int(Manager+0x1ac);
        Table=Ptr(Manager+0x18);Active=Int(Ptr(Gesture+0x10)+0xac)-1;
        if(Table<65536||Active>500000||Active< -1)throw new IOException("正在等待游戏加载。");
    }
    public long Entity(int i){
        if(i<0||i>=500000)return 0;
        long a=Ptr(Table+8L*i); return a>65536 && Int(a+0x10)==i+1?a:0;
    }
    public Pose Transform(long a){
        var b=Bytes(a+0x24,32);
        return new Pose{Pos=V.From(b,0),Scale=BitConverter.ToSingle(b,12),U=V.From(b,16),W=BitConverter.ToSingle(b,28)};
    }
    public Camera View(){
        var b=Bytes(Gesture+0x94,56); double scale=2*BitConverter.ToSingle(b,0);
        return new Camera{Eye=V.From(b,8),Corner=V.From(b,20),H=V.From(b,32)*scale,Vt=V.From(b,44)*(2*BitConverter.ToSingle(b,4))};
    }
    public bool? Done(Item i) {
        long a=Entity(i.id); if(a==0)return null;
        if(i.kind=="ep")return Int(a+0xd8)!=0;
        if(i.kind=="audio")return Int(a+0xe8)!=0;
        if(i.kind=="obelisk")return null;
        return Int(a+0x298)!=0 || Float(a+0x294)==1;
    }
}
}


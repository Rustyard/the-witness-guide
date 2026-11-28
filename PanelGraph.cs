using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
namespace IslandGuide {
public sealed class PanelGraph {
    public int id,style,cyl; public int[] grid,flags,A,B,deco,sym,seq; public float[] xy;
    public float[] cylinder;
    static int[] IntArray(Game g,long slot,int count){
        if(count==0)return new int[0];var v=new int[count];Buffer.BlockCopy(g.Bytes(g.Ptr(slot),count*4),0,v,0,count*4);return v;
    }
    static int Count(Game g,long a,int max){int n=g.Int(a);if(n<0||n>max)throw new IOException("题面正在生成。");return n;}
    public static PanelGraph Read(Game g,int id){
        long a=g.Entity(id);if(a==0)throw new IOException("题面未加载。");
        int n=Count(g,a+0x3b4,2048),m=Count(g,a+0x3b8,6000),d=Count(g,a+0x430,1024);
        if(n<2||m<1)throw new IOException("请等待题面点亮。");
        var coords=new float[n*2];Buffer.BlockCopy(g.Bytes(g.Ptr(a+0x3c0),n*8),0,coords,0,n*8);
        var graph=new PanelGraph{id=id,style=g.Int(a+0x448),cyl=g.Int(a+0x2f4)&255,grid=new[]{g.Int(a+0x440),g.Int(a+0x444)},xy=coords,flags=IntArray(g,a+0x3c8,n),A=IntArray(g,a+0x3d0,m),B=IntArray(g,a+0x3d8,m),deco=IntArray(g,a+0x418,d),sym=g.Ptr(a+0x438)==0?new int[0]:IntArray(g,a+0x438,n),seq=IntArray(g,a+0x458,Count(g,a+0x454,2048)),cylinder=new[]{g.Float(a+0x2f8),g.Float(a+0x2fc),g.Float(a+0x300)}};
        if(graph.A.Concat(graph.B).Any(i=>i<0||i>=n)||coords.Any(x=>float.IsNaN(x)||float.IsInfinity(x)))throw new IOException("题面不完整。");
        return graph;
    }
    public bool Same(PanelGraph other){
        return other!=null && id==other.id && style==other.style && cyl==other.cyl && grid.SequenceEqual(other.grid) && xy.SequenceEqual(other.xy) && flags.SequenceEqual(other.flags)&&A.SequenceEqual(other.A)&&B.SequenceEqual(other.B)&&deco.SequenceEqual(other.deco)&&sym.SequenceEqual(other.sym)&&seq.SequenceEqual(other.seq);
    }
    public uint RouteSignature(){
        unchecked{
            uint hash=2166136261;
            foreach(var values in new[]{new[]{id,style,cyl},grid,flags,A,B,deco,sym,seq}){
                hash=(hash^(uint)values.Length)*16777619;
                foreach(int value in values)hash=(hash^(uint)value)*16777619;
            }
            return hash;
        }
    }
}
public sealed class PuzzleSearch {
    readonly PanelGraph g; readonly int w,h,cols;readonly List<int>[] neighbors;readonly bool[] used;
    readonly List<int> path=new List<int>(); readonly CancellationToken cancel; readonly Stopwatch timer=Stopwatch.StartNew();
    readonly int[] mirror;readonly int[] dotNodes;int visits; public bool Exhausted;
    Func<int[],bool> acceptRoute;
    int requiredEnd=-1;
    public PuzzleSearch(PanelGraph graph,CancellationToken token){
        g=graph;cancel=token;w=g.grid[0];h=g.grid[1];cols=w-(g.cyl!=0?0:1);
        neighbors=g.flags.Select(f=>new List<int>()).ToArray();used=new bool[g.flags.Length];
        for(int i=0;i<g.A.Length;i++){neighbors[g.A[i]].Add(g.B[i]);neighbors[g.B[i]].Add(g.A[i]);}
        mirror=g.sym.Length==g.flags.Length && g.sym.Where((m,i)=>m>=0&&m!=i).Any()?g.sym:null;
        dotNodes=Enumerable.Range(0,g.flags.Length).Where(i=>(g.flags[i]&32)!=0).ToArray();
    }
    public int[] Solve(){
        if(g.seq.Length>1 && g.seq.All(i=>i>=0&&i<used.Length) && (g.flags[g.seq[0]]&2)!=0 && (g.flags[g.seq.Last()]&1)!=0 && Enumerable.Range(1,g.seq.Length-1).All(i=>neighbors[g.seq[i-1]].Contains(g.seq[i])))return g.seq;
        foreach(int start in Enumerable.Range(0,used.Length).Where(i=>(g.flags[i]&2)!=0))if(Search(start))return path.ToArray();
        Exhausted=true;return null;
    }
    public bool Accepts(int[] route){
        if(route.Length<2||route.Any(i=>i<0||i>=used.Length))return false;
        if((g.flags[route[0]]&2)==0||(g.flags[route.Last()]&1)==0)return false;
        for(int n=0;n<route.Length;n++){
            int i=route[n],m=mirror==null?-1:mirror[i];
            if(used[i]||(mirror!=null&&(m<0||m>=used.Length||m==i||used[m]||
                (g.flags[i]&0x200)!=0||(g.flags[m]&0x100)!=0)))return false;
            if(n>0&&(!neighbors[route[n-1]].Contains(i)||
                (m>=0&&!neighbors[mirror[route[n-1]]].Contains(m))))return false;
            if(n+1<route.Length&&(g.flags[i]&1)!=0)return false;
            used[i]=true;if(m>=0)used[m]=true;
            path.Add(i);
        }
        return (mirror==null||(g.flags[mirror[route.Last()]]&1)!=0)&&dotNodes.All(i=>used[i])&&ValidateRegions();
    }
    public int[][] FindRoutes(int count,int milliseconds,IEnumerable<int[]> existing,bool byBranch){
        var result=new List<int[]>();
        if(byBranch){
            foreach(int end in Enumerable.Range(0,used.Length).Where(i=>(g.flags[i]&1)!=0))
                foreach(int start in Enumerable.Range(0,used.Length).Where(i=>(g.flags[i]&2)!=0))
                    foreach(int first in neighbors[start]){
                        if(existing.Concat(result).Any(p=>p.Length>1&&p[0]==start&&p[1]==first&&p.Last()==end))continue;
                        requiredEnd=end;
                        timer.Restart();visits=0;searchLimit=milliseconds;
                        acceptRoute=p=>true;
                        try{
                            if(Search(start,first))result.Add(path.ToArray());
                        }catch(TimeoutException){}
                        path.Clear();Array.Clear(used,0,used.Length);
                        if(result.Count>=count)return result.ToArray();
                    }
        }else{
            var known=new HashSet<string>(existing.Select(p=>String.Join(",",p)));
            searchLimit=milliseconds;timer.Restart();visits=0;
            acceptRoute=p=>{
                if(known.Add(String.Join(",",p)))result.Add(p);
                return result.Count>=count;
            };
            try{
                foreach(int start in Enumerable.Range(0,used.Length).Where(i=>(g.flags[i]&2)!=0))
                    if(Search(start))break;
            }catch(TimeoutException){}
        }
        return result.ToArray();
    }
    public int[][] DestinationRoutes(){
        var result=new List<int[]>();
        foreach(int start in Enumerable.Range(0,used.Length).Where(i=>(g.flags[i]&2)!=0)){
            var previous=Enumerable.Repeat(-1,used.Length).ToArray();
            previous[start]=start;
            var queue=new Queue<int>();queue.Enqueue(start);
            while(queue.Count>0){
                int node=queue.Dequeue();
                if(node!=start&&(g.flags[node]&1)!=0){
                    var route=new List<int>{node};
                    while(node!=start){node=previous[node];route.Add(node);}
                    route.Reverse();result.Add(route.ToArray());
                    continue;
                }
                foreach(int next in neighbors[node]){
                    if(previous[next]>=0)continue;
                    previous[next]=node;queue.Enqueue(next);
                }
            }
        }
        return result.ToArray();
    }
    int searchLimit=4000;
    bool Search(int node,int firstStep=-1){
        if((++visits&255)==0){cancel.ThrowIfCancellationRequested();if(timer.ElapsedMilliseconds>searchLimit)throw new TimeoutException("本轮求解超时。");}
        int m=mirror==null?-1:mirror[node];
        if(used[node] || (mirror!=null && (m<0||m>=used.Length||used[m]||m==node)))return false;
        if(m>=0 && ((g.flags[node]&0x200)!=0 || (g.flags[m]&0x100)!=0))return false;
        used[node]=true;if(m>=0)used[m]=true;path.Add(node);
        if((g.flags[node]&1)!=0){
            if((requiredEnd<0||node==requiredEnd)&&(m<0||(g.flags[m]&1)!=0)
                &&dotNodes.All(i=>used[i])&&ValidateRegions()
                &&(acceptRoute==null||acceptRoute(path.ToArray())))return true;
        }else foreach(int next in neighbors[node])
            if((firstStep<0||firstStep==next)&&(m<0||neighbors[m].Contains(mirror[next]))&&Search(next))return true;
        path.RemoveAt(path.Count-1);used[node]=false;if(m>=0)used[m]=false;return false;
    }
    static long Pair(int a,int b){return ((long)Math.Min(a,b)<<32)|(uint)Math.Max(a,b);}
    bool ValidateRegions(){
        if(g.deco.All(v=>v==0))return true;
        if(w<2||h<2||w*h>used.Length||g.deco.Length!=cols*(h-1))return false;
        var walls=new HashSet<long>();MarkWalls(path,walls);
        if(mirror!=null)MarkWalls(path.Select(i=>mirror[i]).ToList(),walls);
        int n=g.deco.Length; bool[] seen=new bool[n];
        for(int cell=0;cell<n;cell++){
            if(seen[cell])continue;var stack=new Stack<int>();var region=new List<int>();stack.Push(cell);seen[cell]=true;
            while(stack.Count>0){
                int k=stack.Pop(),x=k%cols,y=k/cols;region.Add(k);
                int left=y*w+x,right=y*w+(x+1)%w;
                int topLeft=left+w,topRight=right+w;
                long[] sides={Pair(left,topLeft),Pair(right,topRight),Pair(left,right),Pair(topLeft,topRight)};
                int[] adj={x>0?k-1:g.cyl!=0?k+cols-1:-1,x+1<cols?k+1:g.cyl!=0?k-cols+1:-1,y>0?k-cols:-1,y+2<h?k+cols:-1};
                int value=g.deco[k];if((value&0xf00)==0x600 && sides.Count(e=>walls.Contains(e))!=((value>>16)&15))return false;
                for(int j=0;j<4;j++){int neighbor=adj[j];if(neighbor>=0 && !seen[neighbor] && !walls.Contains(sides[j])){stack.Push(neighbor);seen[neighbor]=true;}}
            }
            var symbols=region.Select(i=>g.deco[i]).Where(v=>v!=0).ToList();
            if(symbols.Any(v=>!new[]{0x100,0x200,0x400,0x600}.Contains(v&0xf00)))return false;
            if(symbols.Where(v=>(v&0xf00)==0x100).Select(v=>v&15).Distinct().Count()>1)return false;
            if(symbols.Where(v=>(v&0xf00)==0x200).Any(s=>symbols.Count(v=>(v&15)==(s&15))!=2))return false;
            var polys=symbols.Where(v=>(v&0xf00)==0x400).ToArray();if(polys.Length>0&&!Tiles(region,polys))return false;
        }
        return true;
    }
    void MarkWalls(IList<int> steps,HashSet<long> walls){
        int last=-1;
        foreach(int i in steps)if(i<w*h){if(last>=0)walls.Add(Pair(last,i));last=i;}
    }
    bool Tiles(List<int> region,int[] polys){
        var remaining=new HashSet<int>(region);
        var pieces=new List<List<int[]>>();
        foreach(int val in polys){
            if((val&0x2000)!=0)return false;
            var points=new List<Tuple<int,int>>();
            for(int x=0;x<4;x++)for(int y=0;y<4;y++)if(((uint)val & (1u<<(16+4*y+x)))!=0)points.Add(Tuple.Create(x,y));
            if(points.Count==0)return false;
            var variants=new List<int[]>();
            for(int r=0;r<((val&0x1000)==0?1:4);r++){
                int minx=points.Min(a=>a.Item1),miny=points.Min(a=>a.Item2);
                variants.Add(points.Select(a=>(a.Item1-minx)+32*(a.Item2-miny)).ToArray());
                points=points.Select(a=>Tuple.Create(-a.Item2,a.Item1)).ToList();
            }pieces.Add(variants);
        }
        if(pieces.Sum(p=>p[0].Length)!=region.Count)return false;
        return Pack(remaining,pieces,0);
    }
    bool Pack(HashSet<int> free,List<List<int[]>> pieces,int p){
        cancel.ThrowIfCancellationRequested();if(timer.ElapsedMilliseconds>searchLimit)throw new TimeoutException("本轮求解超时。");
        if(p==pieces.Count)return free.Count==0;
        for(int y=0;y<h-1;y++)for(int x=0;x<cols;x++)foreach(var variant in pieces[p]){
            var use=new List<int>();foreach(int q in variant){int xx=x+q%32,yy=y+q/32;if(g.cyl!=0)xx%=cols;if(xx>=cols||yy>=h-1)break;int cell=yy*cols+xx;if(!free.Contains(cell)||use.Contains(cell))break;use.Add(cell);}
            if(use.Count!=variant.Length)continue;foreach(int k in use)free.Remove(k);
            if(Pack(free,pieces,p+1))return true;foreach(int k in use)free.Add(k);
        }return false;
    }
}
}

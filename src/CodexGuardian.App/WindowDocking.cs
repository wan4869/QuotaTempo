using System.Windows;
using Point=System.Windows.Point;
namespace CodexGuardian.App;

public enum DockCorner { TopLeft, TopRight, BottomLeft, BottomRight }

public enum DockEdge { Left, Right, Top, Bottom }
public sealed record EdgeDock(DockEdge Edge,double Offset);

public static class WindowDocking
{
    public const double FlingSpeed=1800;
    public static EdgeDock PredictEdge(Rect area,Rect window,Vector velocity,DockEdge? currentEdge=null,double travel=double.PositiveInfinity)
    {
        var fast=velocity.Length>=FlingSpeed && travel>=110;
        if(fast)
        {
            var x=Math.Clamp(window.X+Math.Clamp(velocity.X*.16,-180,180),area.Left+12,Math.Max(area.Left+12,area.Right-window.Width-12));
            var y=Math.Clamp(window.Y+Math.Clamp(velocity.Y*.16,-180,180),area.Top+12,Math.Max(area.Top+12,area.Bottom-window.Height-12));
            var projected=new Rect(x,y,window.Width,window.Height);
            var horizontal=Math.Abs(velocity.X)>=Math.Abs(velocity.Y);
            var edge=horizontal ? velocity.X>=0 ? DockEdge.Right : DockEdge.Left : velocity.Y>=0 ? DockEdge.Bottom : DockEdge.Top;
            return OnEdge(area,projected,edge);
        }
        if(currentEdge is { } previous && travel<135 && EdgeGap(area,window,previous)<120)
            return OnEdge(area,window,previous);
        return NearestEdge(area,window);
    }
    public static Point GlidePoint(Point start,Point end,Vector velocity,double progress,double seconds)
    {
        var t=Math.Clamp(progress,0,1);
        var tangent=velocity*seconds;
        if(tangent.Length>320)tangent*=320/tangent.Length;
        var smooth=velocity.Length>=FlingSpeed ? t*t*(3-2*t) : 1-Math.Pow(1-t,2.2);
        var push=t*(1-t)*(1-t);
        return new(start.X+(end.X-start.X)*smooth+tangent.X*push,
            start.Y+(end.Y-start.Y)*smooth+tangent.Y*push);
    }
    public static EdgeDock NearestEdge(Rect area,Rect window)
    {
        var distances=new[]{(DockEdge.Left,Math.Abs(window.Left-area.Left)),(DockEdge.Right,Math.Abs(area.Right-window.Right)),(DockEdge.Top,Math.Abs(window.Top-area.Top)),(DockEdge.Bottom,Math.Abs(area.Bottom-window.Bottom))};
        var edge=distances.MinBy(value=>value.Item2).Item1;
        return OnEdge(area,window,edge);
    }
    private static double EdgeGap(Rect area,Rect window,DockEdge edge)=>edge switch
    {
        DockEdge.Left=>Math.Abs(window.Left-area.Left),DockEdge.Right=>Math.Abs(area.Right-window.Right),
        DockEdge.Top=>Math.Abs(window.Top-area.Top),_=>Math.Abs(area.Bottom-window.Bottom)
    };
    private static EdgeDock OnEdge(Rect area,Rect window,DockEdge edge)
    {
        var vertical=edge is DockEdge.Left or DockEdge.Right;
        var offset=vertical ? (window.Top-area.Top-12)/Math.Max(1,area.Height-window.Height-24)
            : (window.Left-area.Left-12)/Math.Max(1,area.Width-window.Width-24);
        return new(edge,Math.Clamp(offset,0,1));
    }
    public static Point EdgePosition(Rect area,double width,double height,EdgeDock dock)=>dock.Edge switch
    {
        DockEdge.Left=>new(area.Left+12,area.Top+12+Math.Max(0,area.Height-height-24)*dock.Offset),
        DockEdge.Right=>new(area.Right-width-12,area.Top+12+Math.Max(0,area.Height-height-24)*dock.Offset),
        DockEdge.Top=>new(area.Left+12+Math.Max(0,area.Width-width-24)*dock.Offset,area.Top+12),
        _=>new(area.Left+12+Math.Max(0,area.Width-width-24)*dock.Offset,area.Bottom-height-12)
    };
    public static Point EdgeOrigin(EdgeDock dock)=>dock.Edge switch {DockEdge.Left=>new(0,dock.Offset),DockEdge.Right=>new(1,dock.Offset),DockEdge.Top=>new(dock.Offset,0),_=>new(dock.Offset,1)};
    public static Point FollowEdge(Rect area,Rect anchor,double width,double height,EdgeDock dock)
    {
        var left=dock.Edge switch {DockEdge.Left=>anchor.Left,DockEdge.Right=>anchor.Right-width,_=>anchor.Left+(anchor.Width-width)*dock.Offset};
        var top=dock.Edge switch {DockEdge.Top=>anchor.Top,DockEdge.Bottom=>anchor.Bottom-height,_=>anchor.Top+(anchor.Height-height)*dock.Offset};
        return new(Math.Clamp(left,area.Left+8,Math.Max(area.Left+8,area.Right-width-8)),Math.Clamp(top,area.Top+8,Math.Max(area.Top+8,area.Bottom-height-8)));
    }
    public static bool Right(DockCorner corner)=>corner is DockCorner.TopRight or DockCorner.BottomRight;
    public static bool Bottom(DockCorner corner)=>corner is DockCorner.BottomLeft or DockCorner.BottomRight;
    public static Point Origin(DockCorner corner)=>new(Right(corner)?1:0,Bottom(corner)?1:0);
    public static DockCorner Nearest(Rect area,Point center)=>center.X<area.Left+area.Width/2
        ? center.Y<area.Top+area.Height/2 ? DockCorner.TopLeft : DockCorner.BottomLeft
        : center.Y<area.Top+area.Height/2 ? DockCorner.TopRight : DockCorner.BottomRight;
    public static Point Position(Rect area,double width,double height,DockCorner corner,double margin=12)=>new(
        Math.Max(area.Left,Right(corner)?area.Right-width-margin:area.Left+margin),
        Math.Max(area.Top,Bottom(corner)?area.Bottom-height-margin:area.Top+margin));
    public static Point Follow(Rect area,Rect anchor,double width,double height,DockCorner corner)=>new(
        Math.Clamp(Right(corner)?anchor.Right-width:anchor.Left,area.Left+8,Math.Max(area.Left+8,area.Right-width-8)),
        Math.Clamp(Bottom(corner)?anchor.Bottom-height:anchor.Top,area.Top+8,Math.Max(area.Top+8,area.Bottom-height-8)));
}

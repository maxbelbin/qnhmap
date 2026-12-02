using System;
using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using System.Linq.Expressions;
using HarmonyLib;
using SharpDX;
using SharpDX.Direct2D1;
using SharpDX.DirectWrite;
using SharpDX.Mathematics.Interop;
using vatsys;
using Map = vatsys.DisplayMaps.Map;

namespace AreaQNH
{
    // Draw in the existing map's background pass. Each ASD supplies its own visibility,
    // projection, font, brush and render target. No profile file or host map list is edited.
    internal static class Scope
    {
        internal static volatile string LastError;
        private delegate Vector2 Projection(object scope, Coordinate coordinate, object frame);
        private delegate Brush BrushFor(object scope, Map map);
        private static Projection project;
        private static BrushFor brushFor;
        private static PropertyInfo clipRectangle;

        internal static void Install()
        {
            var host = typeof(MMI).Assembly;
            var t = host.GetType("vatsys.ASDControlDX",true);
            var frameType = host.GetType("vatsys.RenderParams",true);
            clipRectangle = frameType.GetProperty("ClipRectangle");
            if (clipRectangle == null) throw new MissingMemberException(frameType.FullName,"ClipRectangle");
            var projection = AccessTools.Method(t,"ConvertLLToScreen",new[] { typeof(Coordinate),frameType });
            var select = AccessTools.Method(t,"SelectMapBrush",new[] { typeof(Map) });
            var scope = Expression.Parameter(typeof(object),"scope");
            var coord = Expression.Parameter(typeof(Coordinate),"coordinate");
            var frame = Expression.Parameter(typeof(object),"frame");
            var map = Expression.Parameter(typeof(Map),"map");
            var receiver = Expression.Convert(scope,t);
            project = Expression.Lambda<Projection>(Expression.Call(receiver,projection,coord,
                Expression.Convert(frame,frameType)),scope,coord,frame).Compile();
            brushFor = Expression.Lambda<BrushFor>(Expression.Call(receiver,select,map),scope,map).Compile();
            var paint = AccessTools.Method(t,"PaintMap",new[] { frameType,typeof(RenderTarget),typeof(Map) });
            var hook = typeof(Scope).GetMethod("AfterMap",BindingFlags.NonPublic|BindingFlags.Static);
            new Harmony("org.vatsim.community.areaqnh.overlay").Patch(paint,postfix:new HarmonyMethod(hook));
        }

        private static void AfterMap(object __instance, object renderParams, RenderTarget DC, Map map,
            TextFormat ___mapFontFormat, int ___MapFontHeight, int ___MapFontWidth, StrokeStyle ___dashStyle,
            SharpDX.DirectWrite.Factory ___factory_text)
        {
            var scene = AreaQnhPlugin.Current;
            if (scene.Map == null || !ReferenceEquals(map,scene.Map) || ___mapFontFormat == null) return;
            try
            {
                var brush = brushFor(__instance,map);
                var clip = (RectangleF)clipRectangle.GetValue(renderParams,null);
                int h = Math.Max(1,___MapFontHeight), w = Math.Max(1,___MapFontWidth);
                LastError = Draw(scene,DateTime.UtcNow,clip,h,w,
                    p => project(__instance,new Coordinate(p.Y,p.X),renderParams),
                    s => DC.DrawLine(new RawVector2((float)s.A.X,(float)s.A.Y),
                        new RawVector2((float)s.B.X,(float)s.B.Y),brush,1f,___dashStyle),
                    (text,centre,top) => {
                        // Leave room for the glyphs and centre their measured width on the
                        // stock title. Its average character cell can trim four-digit values.
                        using (var layout = new TextLayout(___factory_text,text,___mapFontFormat,2048,h))
                        {
                            var origin = new RawVector2(centre-layout.Metrics.Width/2,top);
                            DC.DrawTextLayout(origin,layout,brush,DrawTextOptions.None);
                        }
                    });
            }
            catch (Exception e) { LastError = "Map drawing failed: " + e.GetBaseException().Message; }
        }

        internal static string Draw(Scene scene, DateTime now, RectangleF clip, int h, int w,
            Func<Point,Vector2> screen, Action<Segment> drawLine, Action<string,float,float> drawLabel)
        {
            string lineError = null;
            Func<Point,Point> projectPoint = point => {
                var v = screen(point); return new Point(v.X,v.Y);
            };
            foreach (var a in scene.Areas)
            {
                if (a.Forecast == null || !a.Forecast.Current(now) || a.Drawing.Paths.Count == 0) continue;
                try
                {
                    var ring = a.Zone.Ring.Select(projectPoint).ToArray();
                    // vatSys renders straight edges between projected zone vertices.
                    // A ring wholly beyond one side of the scope cannot contain a visible stroke.
                    if (ring.All(p => p.X < clip.Left) || ring.All(p => p.X > clip.Right) ||
                        ring.All(p => p.Y < clip.Top) || ring.All(p => p.Y > clip.Bottom)) continue;
                    var edges = Geometry.Edges(ring).ToArray();
                    foreach (var path in a.Drawing.Paths)
                    foreach (var stroke in Cut.OnScope(path.Select(projectPoint).ToArray(),ring,edges))
                        drawLine(stroke);
                }
                catch (Exception e)
                {
                    lineError = "Area " + a.Zone.Number + " boundary: " + e.GetBaseException().Message;
                }
            }

            var used = new List<RectangleF>();
            var visible = new List<ZoneView>();
            foreach (var a in scene.Areas)
            {
                var p = screen(a.Zone.Anchor);
                if (!clip.Contains(p)) continue;
                float width = w * ("Area " + a.Zone.Number).Length;
                var title = new RectangleF(p.X-width/2,p.Y-h,width,h);
                if (Overlaps(used,title)) continue;
                used.Add(title);
                visible.Add(a);
            }

            // Give each visible area number its pressure first. Only supplementary
            // labels yield to other text when there is too little space on the scope.
            foreach (var a in visible)
            {
                var p = screen(a.Zone.Anchor);
                bool showCaption = (a.Forecast != null && a.Forecast.Current(now)) || now < a.UpcomingFrom;
                string value = showCaption ? a.Drawing.Caption : "NO DATA";
                float width = w * value.Length;
                var box = new RectangleF(p.X-width/2,p.Y+1,width,h);
                if (!clip.Intersects(box)) continue;
                drawLabel(value,p.X,box.Top);
                used.Add(box);
            }
            foreach (var a in scene.Areas)
            {
                if (a.Forecast == null || !a.Forecast.Current(now)) continue;
                foreach (var tag in a.Drawing.Labels)
                {
                    var p = screen(tag.At);
                    float width = w * tag.Value.Length;
                    var box = new RectangleF(p.X-width/2,p.Y-h/2f,width,h);
                    if (!clip.Intersects(box) || Overlaps(used,box)) continue;
                    drawLabel(tag.Value,p.X,box.Top);
                    used.Add(box);
                }
            }
            var watches = scene.Watches?.Snapshot;
            if (watches != null && watches.Changes.Count > 0)
            {
                foreach (var area in visible)
                {
                    var change = watches.Recent(area.Zone.Number,now);
                    if (change == null || area.Forecast == null || !area.Forecast.Current(now)) continue;
                    var p = screen(area.Zone.Anchor);
                    float width = w * change.Message.Length;
                    var box = new RectangleF(p.X-width/2,p.Y+h+2,width,h);
                    if (!clip.Intersects(box) || Overlaps(used,box)) continue;
                    drawLabel(change.Message,p.X,box.Top);
                    used.Add(box);
                }
            }
            return lineError;
        }

        private static bool Overlaps(List<RectangleF> used, RectangleF box)
        {
            foreach (var other in used) if (other.Intersects(box)) return true;
            return false;
        }
    }
}

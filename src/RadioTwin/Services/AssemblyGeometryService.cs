using RadioTwin.Models;

namespace RadioTwin.Services;

/// <summary>One assembly geometry source for viewing and mesh export. All dimensions are millimetres.</summary>
public static class AssemblyGeometryService
{
    public static IReadOnlyList<AssemblySceneObject> Objects(PcbDocument pcb,Assembly3DDocument assembly,bool includeConstruction=false,bool boardOnly=false)
    {
        var objects=new List<AssemblySceneObject>();var c=assembly.Enclosure;
        void Add(string name,string color,double x,double y,double z,double sx,double sy,double sz,ScenePrimitiveKind kind=ScenePrimitiveKind.Box,double opacity=1)
            =>objects.Add(new(){Name=name,ColorHex=color,X=x,Y=y,Z=z,SizeX=sx,SizeY=sy,SizeZ=sz,Kind=kind,Opacity=opacity,IsLocked=true});
        objects.Add(PcbBoardMeshService.Substrate(pcb, c.BoardOffsetX, c.BoardOffsetY, assembly.BoardElevation));
        if (assembly.ShowSolderMask)
        {
            objects.Add(PcbBoardMeshService.Mask(pcb, "F.Mask", c.BoardOffsetX, c.BoardOffsetY, assembly.BoardElevation));
            objects.Add(PcbBoardMeshService.Mask(pcb, "B.Mask", c.BoardOffsetX, c.BoardOffsetY, assembly.BoardElevation));
        }
        foreach(var track in pcb.Tracks.Where(t=>t.Layer is "F.Cu" or "B.Cu"))
        {
            var dx=track.EndX-track.StartX;var dy=track.EndY-track.StartY;var length=Math.Sqrt(dx*dx+dy*dy);
            if(length<.001||!double.IsFinite(length))continue;
            Add("Track "+track.Id,assembly.ShowSolderMask?"#397F56":"#C5A763",c.BoardOffsetX+(track.StartX+track.EndX)/2-pcb.Width/2,
                c.BoardOffsetY+(track.StartY+track.EndY)/2-pcb.Height/2,
                assembly.BoardElevation+(track.Layer=="B.Cu"?-1:1)*(pcb.Thickness/2+.018),length,Math.Max(.01,track.Width),.035);
            objects[^1].RotationZ=Math.Atan2(dy,dx)*180/Math.PI;
        }
        foreach(var f in pcb.Footprints.Where(f=>!f.IsOrphaned))foreach(var p in f.Pads)
        {
            if(!new[]{p.Width,p.Height,p.OffsetX,p.OffsetY}.All(double.IsFinite)||p.Width<=0||p.Height<=0)continue;
            var pos=PcbDesignService.PadPosition(f,p);
            foreach(var side in p.Drill>0?new[]{-1,1}:f.Side=="B.Cu"?new[]{-1}:f.Side=="F.Cu"?new[]{1}:[])
            {
                if (p.Drill > 0)
                {
                    AddRing(pos.X, pos.Y, Math.Max(p.Width, p.Height), p.Drill, side);
                    continue;
                }
                Add($"Pad {f.Reference}.{p.Number}","#D1AE62",c.BoardOffsetX+pos.X-pcb.Width/2,c.BoardOffsetY+pos.Y-pcb.Height/2,
                    assembly.BoardElevation+side*(pcb.Thickness/2+.025),p.Width,p.Height,.05,
                    p.Shape.Equals("Circle",StringComparison.OrdinalIgnoreCase)?ScenePrimitiveKind.Cylinder:ScenePrimitiveKind.Box);
                objects[^1].RotationZ=f.Rotation;
            }
        }
        foreach (var via in pcb.Vias)
        {
            if (via.StartLayer == "F.Cu" || via.EndLayer == "F.Cu") AddRing(via.X, via.Y, via.Diameter, via.Drill, 1);
            if (via.StartLayer == "B.Cu" || via.EndLayer == "B.Cu") AddRing(via.X, via.Y, via.Diameter, via.Drill, -1);
        }
        void AddRing(double x, double y, double diameter, double drill, int side)
        {
            if (!double.IsFinite(diameter) || !double.IsFinite(drill) || diameter <= drill || drill <= 0) return;
            var ring = new AssemblySceneObject
            {
                Name = "Copper annulus", Kind = ScenePrimitiveKind.ImportedMesh, IsLocked = true,
                X = c.BoardOffsetX + x - pcb.Width / 2, Y = c.BoardOffsetY + y - pcb.Height / 2,
                Z = assembly.BoardElevation + side * (pcb.Thickness / 2 + .014),
                ColorHex = "#D1AE62"
            };
            const int segments = 16;
            for (var i = 0; i < segments; i++)
            {
                var angle = i * 2 * Math.PI / segments;
                var dx = Math.Cos(angle) / 2; var dy = Math.Sin(angle) / 2;
                ring.Vertices.Add(new(dx * diameter, dy * diameter, 0));
                ring.Vertices.Add(new(dx * drill, dy * drill, 0));
                var a = i * 2; var b = (i + 1) % segments * 2;
                ring.TriangleIndices.AddRange([a, b, b + 1, a, b + 1, a + 1]);
            }
            objects.Add(ring);
        }
        if(!boardOnly && !assembly.SceneObjects.Any(o=>o.IsVisible&&o.ReplacesParametricEnclosure))
        {
            var opacity=Math.Clamp(1-c.Transparency,.05,1);
            Add("Enclosure bottom",c.ColorHex,0,0,c.Wall/2,c.Width,c.Depth,c.Wall,opacity:opacity);
            Add("Enclosure left",c.ColorHex,-c.Width/2+c.Wall/2,0,c.Height/2,c.Wall,c.Depth,c.Height,opacity:opacity);
            Add("Enclosure right",c.ColorHex,c.Width/2-c.Wall/2,0,c.Height/2,c.Wall,c.Depth,c.Height,opacity:opacity);
            Add("Enclosure front",c.ColorHex,0,-c.Depth/2+c.Wall/2,c.Height/2,c.Width-2*c.Wall,c.Wall,c.Height,opacity:opacity);
            Add("Enclosure back",c.ColorHex,0,c.Depth/2-c.Wall/2,c.Height/2,c.Width-2*c.Wall,c.Wall,c.Height,opacity:opacity);
            if(c.ShowLid)Add("Enclosure lid",c.ColorHex,0,0,c.Height+c.LidGap+(c.ExplodedView?Math.Max(12,c.Height*.55):0),c.Width,c.Depth,c.Wall,opacity:opacity);
        }
        foreach(var s in boardOnly ? Enumerable.Empty<EnclosureStandoff>() : assembly.Standoffs)
            Add("Standoff "+s.Id,"#A1ABB2",s.X,s.Y,c.Wall+s.Height/2,s.Diameter,s.Diameter,s.Height,ScenePrimitiveKind.Cylinder);
        if(includeConstruction)foreach(var cut in assembly.Cutouts)
        {
            var width=cut.Shape==EnclosureCutoutShape.Circle?cut.Diameter:cut.Width;
            var height=cut.Shape==EnclosureCutoutShape.Circle?cut.Diameter:cut.Height;
            var tool=cut.Face switch
            {
                EnclosureFace.Front=>(cut.X,-c.Depth/2,cut.Z,width,c.Wall*3,height),
                EnclosureFace.Back=>(cut.X,c.Depth/2,cut.Z,width,c.Wall*3,height),
                EnclosureFace.Left=>(-c.Width/2,cut.X,cut.Z,c.Wall*3,width,height),
                EnclosureFace.Right=>(c.Width/2,cut.X,cut.Z,c.Wall*3,width,height),
                EnclosureFace.Bottom=>(cut.X,cut.Z,0d,width,height,c.Wall*3),
                _=>(cut.X,cut.Z,c.Height,width,height,c.Wall*3)
            };
            Add("CUTOUT_TOOL "+cut.Name,"#D25A43",tool.Item1,tool.Item2,tool.Item3,tool.Item4,tool.Item5,tool.Item6);
            objects[^1].Role=SceneObjectRole.Reference;
        }
        var active=pcb.Footprints.Where(f=>!f.IsOrphaned&&f.IsFitted).Select(f=>f.Id).ToHashSet();
        objects.AddRange(assembly.SceneObjects.Where(o=>o.IsVisible&&(string.IsNullOrEmpty(o.LinkedFootprintId)||active.Contains(o.LinkedFootprintId))));
        return objects;
    }
}

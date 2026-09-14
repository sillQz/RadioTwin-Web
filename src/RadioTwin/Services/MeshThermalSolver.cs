using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed record ThermalMeshResult(int Columns,int Rows,double CellWidthMm,double CellHeightMm,double[] Temperatures,double MinimumC,double MaximumC,double AverageC,int Iterations,double ResidualC);

/// <summary>Steady-state 2D finite-difference PCB conduction/convection solver.</summary>
public sealed class MeshThermalSolver
{
    public ThermalMeshResult Solve(PcbDocument pcb,SchematicDocument schematic,Assembly3DDocument assembly,int columns=64,int rows=40,int maxIterations=4000,double tolerance=.002)
    {
        columns=Math.Clamp(columns,12,180);rows=Math.Clamp(rows,8,140);var ambient=assembly.Environment.AmbientTemperature;var a=Enumerable.Repeat(ambient,columns*rows).ToArray();var b=(double[])a.Clone();var source=new double[a.Length];
        foreach(var footprint in pcb.Footprints){var power=AssemblyEngineeringService.EstimatePower(footprint);if(assembly.Environment.ShortCircuit&&assembly.Environment.ShortFootprintId==footprint.Id)power+=Math.Min(120,Math.Pow(assembly.Environment.SupplyVoltage,2)/Math.Max(.01,assembly.Environment.ShortResistance));var ix=Math.Clamp((int)(footprint.X/Math.Max(.001,pcb.Width)*(columns-1)),0,columns-1);var iy=Math.Clamp((int)(footprint.Y/Math.Max(.001,pcb.Height)*(rows-1)),0,rows-1);source[iy*columns+ix]+=power;}
        var wind=assembly.Environment.WindSpeed;var convection=.012+.006*Math.Sqrt(Math.Max(0,wind))+.00002*assembly.Enclosure.VentArea;var spread=.18;var residual=0d;var iteration=0;
        for(;iteration<maxIterations;iteration++)
        {
            residual=0;
            for(var y=0;y<rows;y++)for(var x=0;x<columns;x++)
            {
                var i=y*columns+x;var left=a[y*columns+Math.Max(0,x-1)];var right=a[y*columns+Math.Min(columns-1,x+1)];var up=a[Math.Max(0,y-1)*columns+x];var down=a[Math.Min(rows-1,y+1)*columns+x];var next=(left+right+up+down+source[i]/spread+convection*ambient)/(4+convection);b[i]=next;residual=Math.Max(residual,Math.Abs(next-a[i]));
            }
            (a,b)=(b,a);if(residual<tolerance)break;
        }
        return new ThermalMeshResult(columns,rows,pcb.Width/columns,pcb.Height/rows,a,a.Min(),a.Max(),a.Average(),iteration+1,residual);
    }
}

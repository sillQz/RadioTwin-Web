using System.Numerics;

namespace RadioTwin.Services;

public sealed record RfCalculationResult(double EffectivePermittivity,double CharacteristicImpedanceOhm,double GuidedWavelengthMm,double DelayPs,double ConductorLossDb,double GammaMagnitude,double GammaPhaseDeg,double Vswr,double ReturnLossDb,double FreeSpaceLossDb,double ReceivedPowerDbm);
public sealed record RfSweepPoint(double FrequencyMhz,double S11Db,double InsertionLossDb);

public sealed class RfEngineeringService
{
    public RfCalculationResult Calculate(double frequencyMhz,double er,double substrateHeightMm,double widthMm,double copperThicknessUm,double lengthMm,double loadR,double loadX,double distanceKm,double txPowerDbm,double txGainDbi,double rxGainDbi)
    {
        frequencyMhz=Math.Max(.001,frequencyMhz);er=Math.Max(1.0001,er);var h=Math.Max(.001,substrateHeightMm);var w=Math.Max(.001,widthMm);var wh=w/h;
        var ee=(er+1)/2+(er-1)/2/Math.Sqrt(1+12/wh)+(wh<1?.04*Math.Pow(1-wh,2):0);
        var z0=wh<=1?60/Math.Sqrt(ee)*Math.Log(8/wh+wh/4):120*Math.PI/(Math.Sqrt(ee)*(wh+1.393+.667*Math.Log(wh+1.444)));
        var c=299_792_458.0;var lambda=c/(frequencyMhz*1e6*Math.Sqrt(ee))*1000;var delay=lengthMm/1000*Math.Sqrt(ee)/c*1e12;
        var copperCorrection=Math.Max(.2,35/Math.Max(1,copperThicknessUm));var conductorLoss=.018*Math.Sqrt(frequencyMhz/1000)*lengthMm/100*copperCorrection*Math.Sqrt(50/Math.Max(5,z0));
        var gamma=(new Complex(loadR,loadX)-z0)/(new Complex(loadR,loadX)+z0);var gm=Math.Min(.999999,gamma.Magnitude);var vswr=(1+gm)/(1-gm);var rl=-20*Math.Log10(Math.Max(1e-12,gm));
        var fspl=distanceKm<=0?0:32.44+20*Math.Log10(frequencyMhz)+20*Math.Log10(distanceKm);var rx=txPowerDbm+txGainDbi+rxGainDbi-fspl-conductorLoss;
        return new(ee,z0,lambda,delay,conductorLoss,gm,Math.Atan2(gamma.Imaginary,gamma.Real)*180/Math.PI,vswr,rl,fspl,rx);
    }
    public IReadOnlyList<RfSweepPoint> Sweep(double centerMhz,double spanMhz,double er,double h,double w,double copper,double length,double loadR,double loadX)
    {
        var points=new List<RfSweepPoint>();for(var i=0;i<=100;i++){var f=Math.Max(.001,centerMhz-spanMhz/2+spanMhz*i/100);var r=Calculate(f,er,h,w,copper,length,loadR,loadX,1,0,0,0);var phaseMismatch=Math.Abs(f-centerMhz)/Math.Max(1,spanMhz/2);var s11=-Math.Max(.05,r.ReturnLossDb)+phaseMismatch*phaseMismatch*8;points.Add(new(f,Math.Min(0,s11),r.ConductorLossDb+phaseMismatch*phaseMismatch*.35));}return points;
    }
}

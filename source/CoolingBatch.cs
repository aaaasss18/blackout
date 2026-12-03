// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

internal enum CoolingBatchResult { Applied, Restored, Unconfirmed, Interrupted }

internal static class CoolingBatch
{
    internal static async Task<CoolingBatchResult> Apply(string preset,FanReading[] targets,
        Func<CoolingCommand,Task<ThermalFrame>> exchange,Func<bool> current,Func<bool> cancelled=null)
    {
        var touched=new Stack<FanReading>();
        foreach(var fan in targets)
        {
            if(!current())return CoolingBatchResult.Interrupted;
            touched.Push(fan);
            var frame=await exchange(new CoolingCommand{Op="curve",Preset=preset,Fan=fan.Id});
            if(!current())return CoolingBatchResult.Interrupted;
            if(!frame.Applied || !HasPreset(frame,fan.Id,preset) || cancelled!=null && cancelled())
                return await Restore(preset,frame,touched,exchange,current);
        }
        return CoolingBatchResult.Applied;
    }

    private static async Task<CoolingBatchResult> Restore(string preset,ThermalFrame frame,Stack<FanReading> touched,
        Func<CoolingCommand,Task<ThermalFrame>> exchange,Func<bool> current)
    {
        bool restored=true;
        foreach(var before in touched)
        {
            if(!current())return CoolingBatchResult.Interrupted;
            var fan=frame.Fans.FirstOrDefault(f=>f.Id==before.Id);
            if(SameMode(fan,before))continue;
            if(fan==null || fan.Mode!="curve" || fan.Preset!=preset)
            {
                restored=false;
                continue;
            }

            var command=PreviousMode(before);
            frame=await exchange(command);
            if(!current())return CoolingBatchResult.Interrupted;
            if(frame.Applied && SameMode(frame.Fans.FirstOrDefault(f=>f.Id==before.Id),before))continue;

            restored=false;
            if(HasPreset(frame,before.Id,preset))
                frame=await exchange(new CoolingCommand{Op="auto",Fan=before.Id});
        }
        return !current()?CoolingBatchResult.Interrupted:restored?CoolingBatchResult.Restored:CoolingBatchResult.Unconfirmed;
    }

    private static bool HasPreset(ThermalFrame frame,string id,string preset)
    {
        return frame.Fans.Any(f=>f.Id==id && f.Mode=="curve" && f.Preset==preset);
    }

    private static bool SameMode(FanReading a,FanReading b)
    {
        return a!=null && a.Mode==b.Mode && (a.Mode!="curve" || a.Preset==b.Preset && a.Low==b.Low && a.Middle==b.Middle) &&
            (a.Mode!="manual" || a.FixedDuty==b.FixedDuty);
    }

    private static CoolingCommand PreviousMode(FanReading before)
    {
        if(before.Mode=="curve" && before.Low.HasValue && before.Middle.HasValue)
            return new CoolingCommand{Op="curve",Fan=before.Id,Preset=before.Preset,Low=before.Low.Value,Middle=before.Middle.Value};
        if(before.Mode=="manual" && before.FixedDuty.HasValue)
            return new CoolingCommand{Op="manual",Fan=before.Id,Duty=before.FixedDuty.Value};
        return new CoolingCommand{Op="auto",Fan=before.Id};
    }
}

using System;
using System.Reflection;
using MagicaCloth2;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

// The game uses opposite-endpoint friction only in angle restoration; its
// angle-limit pass still uses each endpoint's own friction. Keep both covered.
public static class PrismGameAngleRestorationRegression
{
    static float3 Solve(bool restoration,float childFriction,float parentFriction)
    {
        var team=new TeamManager.TeamData
        {
            particleChunk=new DataChunk(0,2),proxyCommonChunk=new DataChunk(0,2),
            baseLineChunk=new DataChunk(0,1),baseLineDataChunk=new DataChunk(0,2),gravityDot=1
        };
        var param=new ClothParameters();
        param.angleConstraint=new AngleConstraint.AngleConstraintParams
        {
            useAngleRestoration=restoration,restorationStiffness=new float4x4(.1f),
            restorationVelocityAttenuation=.6f,useAngleLimit=!restoration,
            limitCurveData=new float4x4(10),limitstiffness=1
        };
        using var attributes=new NativeArray<VertexAttribute>(new[]{VertexAttribute.Fixed,VertexAttribute.Move},Allocator.Temp);
        using var depths=new NativeArray<float>(new[]{0f,1f},Allocator.Temp);
        using var parents=new NativeArray<int>(new[]{-1,0},Allocator.Temp);
        using var starts=new NativeArray<ushort>(new ushort[]{0},Allocator.Temp);
        using var counts=new NativeArray<ushort>(new ushort[]{2},Allocator.Temp);
        using var order=new NativeArray<ushort>(new ushort[]{0,1},Allocator.Temp);
        using var next=new NativeArray<float3>(new[]{float3.zero,new float3(1,0,0)},Allocator.Temp);
        using var velocityPos=new NativeArray<float3>(next.ToArray(),Allocator.Temp);
        using var friction=new NativeArray<float>(new[]{parentFriction,childFriction},Allocator.Temp);
        using var basis=new NativeArray<float3>(new[]{float3.zero,new float3(0,-1,0)},Allocator.Temp);
        using var rotations=new NativeArray<quaternion>(new[]{quaternion.identity,quaternion.identity},Allocator.Temp);
        using var lengths=new NativeArray<float>(2,Allocator.Temp);
        using var localPos=new NativeArray<float3>(2,Allocator.Temp);
        using var localRot=new NativeArray<quaternion>(2,Allocator.Temp);
        using var rotation=new NativeArray<quaternion>(2,Allocator.Temp);
        using var vectors=new NativeArray<float3>(2,Allocator.Temp);
        typeof(AngleConstraint).GetMethod("SolverConstraint",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,
            new object[]{new DataChunk(0,1),new float4(1),team,param,attributes,depths,parents,starts,counts,order,
                next,velocityPos,friction,basis,rotations,lengths,localPos,localRot,rotation,vectors});
        if(!math.all(math.isfinite(next[1])) || math.lengthsq(next[0])>1e-12f)
            throw new InvalidOperationException("Angle fixture produced invalid/fixed-root movement");
        return next[1];
    }
    public static void Validate()
    {
        foreach(bool restoration in new[]{true,false})
        {
            var baseline=Solve(restoration,0,0);
            var own=Solve(restoration,.6f,0);
            var opposite=Solve(restoration,0,.6f);
            var equal=restoration?own:opposite;
            var attenuated=restoration?opposite:own;
            if(math.distance(baseline,equal)>1e-6f ||
               math.distance(attenuated,new float3(1,0,0))>=math.distance(baseline,new float3(1,0,0))-.001f)
                throw new InvalidOperationException("Game angle friction weighting regressed: restoration="+restoration);
        }
        Debug.Log("[GameAngleRestorationRegression] PASS restoration=opposite-endpoint limit=own-endpoint fixedRoot=True");
    }
}

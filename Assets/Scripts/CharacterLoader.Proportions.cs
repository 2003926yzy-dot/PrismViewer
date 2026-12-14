using System.Collections.Generic;
using UnityEngine;

public sealed partial class CharacterLoader
{
    // Native AssembleCharacter.ApplyParam writes absolute Head/Arm/Hand scales
    // after assembly, before Magica initialization. Do not multiply scales on
    // repeated loads, or bake these runtime proportions into rest bindposes.
    readonly Dictionary<Transform,Vector3> _proportionRestScales=new();
    Vector3 _proportionModelRestScale=Vector3.one;
    bool _proportionRestCaptured;

    void RestoreCharacterProportionsForBinding()
    {
        if(!_proportionRestCaptured) return;
        foreach(var pair in _proportionRestScales)
            if(pair.Key!=null) pair.Key.localScale=pair.Value;
        if(_modelRoot!=null) _modelRoot.transform.localScale=_proportionModelRestScale;
        _proportionRestScales.Clear(); _proportionRestCaptured=false;
        UpdateProportionedFaceRig();
    }

    void ApplyGameCharacterProportions()
    {
        if(_modelRoot==null) return;
        var p=PrismCharacterBodyParams.Get(_currentCharacterId);
        if(!p.IsFromMaster || !ValidProportion(p.Height) || !ValidProportion(p.Head)) return;
        if(!_proportionRestCaptured)
        {
            _proportionModelRestScale=_modelRoot.transform.localScale;
            foreach(var name in new[]{"Head","LeftArm","RightArm","LeftHand","RightHand"})
                if(_boneMap.TryGetValue(name,out var bone) && bone!=null) _proportionRestScales[bone]=bone.localScale;
            _proportionRestCaptured=true;
        }
        _modelRoot.transform.localScale=Vector3.Scale(_proportionModelRestScale,Vector3.one*p.Height);
        Set("Head",p.Head);
        Set("LeftArm",.95f); Set("RightArm",.95f);
        Set("LeftHand",.9f); Set("RightHand",.9f);
        UpdateProportionedFaceRig();

        void Set(string name,float scale)
        {
            if(_boneMap.TryGetValue(name,out var bone) && bone!=null) bone.localScale=Vector3.one*scale;
        }
    }

    static bool ValidProportion(float value) => value>0 && !float.IsNaN(value) && !float.IsInfinity(value);

    void UpdateProportionedFaceRig()
    {
        var rig=_headInstance!=null?_headInstance.GetComponent<PrismFaceRigFollower>():null;
        if(rig!=null && rig.enabled) rig.ApplyNow();
        var hairRig=_hairInstance!=null?_hairInstance.GetComponent<PrismHairRigFollower>():null;
        if(hairRig!=null && hairRig.enabled) hairRig.ApplyNow();
    }
}

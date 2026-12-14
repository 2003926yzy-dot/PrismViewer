using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Authoring data from costumechange.unity and its linked CostumeChange_PP.
// This owns only the isolated preview Volume and restores the camera and
// environment when the mode ends. It does not modify any character material.
internal sealed class PrismWardrobeLighting
{
    private const int VolumeLayer = 30;
    internal const float KeyIntensity = 1f, BloomIntensity = 1f, BloomThreshold = 1.2f, BloomScatter = .7f;
    private static readonly Quaternion KeyRotation = new(.40821788f, -.23456968f, .10938163f, .87542611f);
    internal static readonly Color Sky = new(.212f, .227f, .259f, 1f);
    private static readonly Color Equator = new(.114f, .125f, .133f, 1f);
    private static readonly Color Ground = new(.047f, .043f, .035f, 1f);
    private static Camera _postOwner;

    private Camera _camera;
    private UniversalAdditionalCameraData _cameraData;
    private GameObject _volumeHost;
    private VolumeProfile _profile;
    private bool _priorPost, _priorHdr, _priorTemperature;
    private AntialiasingMode _priorAntialiasing;
    private AntialiasingQuality _priorAntialiasingQuality;
    private LayerMask _priorMask;
    private AmbientMode _priorAmbientMode;
    private Color _priorSky, _priorEquator, _priorGround;
    private float _priorAmbientIntensity, _priorReflection, _priorShadowBias, _priorNormalBias, _priorShadowNear;
    private Light _key;

    internal bool ActiveFor(Camera camera) => _camera != null && _camera == camera;
    internal bool IsActive => _volumeHost != null;
    internal static bool OwnsPostProcessing(Camera camera) => camera != null && camera == _postOwner;

    internal void Enable(Camera camera, Light key)
    {
        if (ActiveFor(camera)) return;
        Disable();
        if (camera == null || key == null) return;
        _camera = camera;
        _key = key;
        _cameraData = camera.GetUniversalAdditionalCameraData();
        _priorHdr = camera.allowHDR;
        _priorPost = _cameraData.renderPostProcessing;
        _priorAntialiasing = _cameraData.antialiasing;
        _priorAntialiasingQuality = _cameraData.antialiasingQuality;
        _priorMask = _cameraData.volumeLayerMask;
        _priorAmbientMode = RenderSettings.ambientMode;
        _priorSky = RenderSettings.ambientSkyColor;
        _priorEquator = RenderSettings.ambientEquatorColor;
        _priorGround = RenderSettings.ambientGroundColor;
        _priorAmbientIntensity = RenderSettings.ambientIntensity;
        _priorReflection = RenderSettings.reflectionIntensity;
        _priorShadowBias = key.shadowBias;
        _priorNormalBias = key.shadowNormalBias;
        _priorShadowNear = key.shadowNearPlane;
        _priorTemperature = key.useColorTemperature;

        _volumeHost = new GameObject("Prism CostumeChange Post-process Volume") { layer = VolumeLayer };
        var volume = _volumeHost.AddComponent<Volume>();
        volume.isGlobal = true;
        _profile = ScriptableObject.CreateInstance<VolumeProfile>();
        var bloom = _profile.Add<Bloom>(false);
        bloom.threshold.Override(BloomThreshold);
        bloom.intensity.Override(BloomIntensity);
        bloom.scatter.Override(BloomScatter);
        // PC_RPAsset has SampleSceneProfile as a quality default, so a
        // different layer mask alone does not exclude its graded defaults.
        // CostumeChange_PP only contains Bloom with standard filtering.
        bloom.highQualityFiltering.Override(false);
        _profile.Add<Vignette>(false).intensity.Override(0f);
        _profile.Add<Tonemapping>(false).mode.Override(TonemappingMode.None);
        _profile.Add<MotionBlur>(false).intensity.Override(0f);
        volume.sharedProfile = _profile;
        _cameraData.volumeLayerMask = 1 << VolumeLayer;
        _cameraData.renderPostProcessing = true;
        camera.allowHDR = true;
        _postOwner = camera;
    }

    internal void Apply(bool sdPreview)
    {
        if (!IsActive || _key == null) return;
        _cameraData.antialiasing = sdPreview ? AntialiasingMode.SubpixelMorphologicalAntiAliasing : _priorAntialiasing;
        _cameraData.antialiasingQuality = sdPreview ? AntialiasingQuality.Medium : _priorAntialiasingQuality;
        // The scene's main directional light is the only serialized light.
        RenderSettings.sun = _key;
        _key.enabled = true;
        _key.transform.rotation = KeyRotation;
        _key.color = Color.white;
        _key.intensity = KeyIntensity;
        _key.useColorTemperature = false;
        _key.shadows = LightShadows.Soft;
        _key.shadowStrength = 1f;
        _key.shadowBias = .05f;
        _key.shadowNormalBias = .4f;
        _key.shadowNearPlane = .2f;
        RenderSettings.ambientMode = AmbientMode.Skybox;
        RenderSettings.ambientSkyColor = Sky;
        RenderSettings.ambientEquatorColor = Equator;
        RenderSettings.ambientGroundColor = Ground;
        RenderSettings.ambientIntensity = 1f;
        RenderSettings.reflectionIntensity = 1f;
    }

    internal void Disable()
    {
        if (!IsActive) return;
        // Remove the Volume immediately, before the end-of-frame destroy.
        _volumeHost.SetActive(false);
        foreach (var effect in _profile.components) CoreUtils.Destroy(effect);
        CoreUtils.Destroy(_profile);
        CoreUtils.Destroy(_volumeHost);
        _profile = null;
        _volumeHost = null;
        if (_cameraData != null)
        {
            _cameraData.renderPostProcessing = _priorPost;
            _cameraData.antialiasing = _priorAntialiasing;
            _cameraData.antialiasingQuality = _priorAntialiasingQuality;
            _cameraData.volumeLayerMask = _priorMask;
        }
        if (_camera != null) _camera.allowHDR = _priorHdr;
        if (_postOwner == _camera) _postOwner = null;
        _camera = null;
        _cameraData = null;
        if (_key != null)
        {
            _key.useColorTemperature = _priorTemperature;
            _key.shadowBias = _priorShadowBias;
            _key.shadowNormalBias = _priorNormalBias;
            _key.shadowNearPlane = _priorShadowNear;
        }
        _key = null;
        RenderSettings.ambientMode = _priorAmbientMode;
        RenderSettings.ambientSkyColor = _priorSky;
        RenderSettings.ambientEquatorColor = _priorEquator;
        RenderSettings.ambientGroundColor = _priorGround;
        RenderSettings.ambientIntensity = _priorAmbientIntensity;
        RenderSettings.reflectionIntensity = _priorReflection;
    }
}

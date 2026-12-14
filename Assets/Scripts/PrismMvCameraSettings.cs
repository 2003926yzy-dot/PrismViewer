using UnityEngine;

internal readonly struct PrismMvCameraSettings
{
    internal const int DefaultWidth = 1920, DefaultHeight = 1080;
    internal const float SensorWidth = 36f;
    const int MinSize = 64, MaxSize = 8192;
    readonly int _width, _height;
    readonly float _focalLength, _zoom;

    PrismMvCameraSettings(int width, int height, float focalLength, float zoom)
    {
        _width = width;
        _height = height;
        _focalLength = focalLength;
        _zoom = zoom;
    }

    internal bool IsCustomized => _width > 0;
    internal int Width => IsCustomized ? _width : DefaultWidth;
    internal int Height => IsCustomized ? _height : DefaultHeight;
    internal float Aspect => (float)Width / Height;
    internal float Zoom => IsCustomized ? _zoom : 1f;

    internal static bool TryCreate(int width, int height, float focalLength, out PrismMvCameraSettings settings) =>
        TryCreate(width, height, focalLength, 1f, out settings);

    internal static bool TryCreate(int width, int height, float focalLength, float zoom, out PrismMvCameraSettings settings)
    {
        settings = default;
        if (width is < MinSize or > MaxSize || height is < MinSize or > MaxSize ||
            !float.IsFinite(focalLength) || focalLength < 0f || !float.IsFinite(zoom) || zoom is < .25f or > 4f)
            return false;

        var requested = new PrismMvCameraSettings(width, height, focalLength, zoom);
        if (focalLength > 0f && (requested.FieldOfView(0f) is < 1f or > 179f)) return false;
        settings = requested;
        return true;
    }

    internal float FieldOfView(float authoredVerticalFov)
    {
        var fov = _focalLength == 0f ? authoredVerticalFov :
            Camera.FocalLengthToFieldOfView(_focalLength, SensorWidth / Aspect);
        return Zoom == 1f ? fov : 2f * Mathf.Atan(Mathf.Tan(fov * .5f * Mathf.Deg2Rad) / Zoom) * Mathf.Rad2Deg;
    }

    internal static Rect FitToPreview(float imageAspect, Rect bounds)
    {
        var width = Mathf.Min(bounds.width, bounds.height * imageAspect);
        var height = width / imageAspect;
        return new Rect(bounds.center.x - width * .5f, bounds.center.y - height * .5f, width, height);
    }

}

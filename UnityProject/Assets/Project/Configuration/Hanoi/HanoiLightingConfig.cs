using System;
using System.IO;
using UnityEngine;

namespace Project.Configuration.Hanoi
{
    public enum HanoiLightingPreset
    {
        HanoiSoftDaylight = 0,
        GoldenHour = 1,
        SoftOvercast = 2,
        GoldenHourWet = 3
    }

    public struct LightingPresetSpec
    {
        public string HdriFileName;
        public float AsphaltWetness;
        public float SunElevationDeg;
        public float SunAzimuthOffsetDeg;
        public float SunKelvin;
        public float SunIntensityLinear;
        public float SunIntensityGamma;
        public float ShadowStrength;
        public float FillIntensityLinear;
        public float FillIntensityGamma;
        public Color FillColor;
        public Color AmbientSky;
        public Color AmbientEquator;
        public Color AmbientGround;
        public Color FogTint;
        public float FogDensity;
        public float SkyExposureLinear;
        public Color SkyTint;
        public float PostExposureLinear;
        public float Contrast;
        public float Saturation;
        public float WhiteBalanceTemp;
        public float BloomIntensity;
        public float VignetteIntensity;
        public Color BackdropColor;
    }

    [Serializable]
    public class HanoiSkyInfo
    {
        public float sun_u = 0.595f;
        public float sun_elevation = 47.9f;
        public float[] horizon = { 0.4503f, 0.4893f, 0.6034f };
    }

    /// <summary>
    /// Runtime-safe Hanoi lighting presets, sky metadata, and horizon backdrop color calculations.
    /// </summary>
    public static class HanoiLightingConfig
    {
        public const string SkyBounceLightName = "SkyBounceFillLight";
        public const float SunKelvin = 5500f;
        public const float FogDensity = 0.00085f;
        public const float ShadowDistance = 150f;

        public static HanoiSkyInfo LoadSkyInfo()
        {
            string jsonPath = Path.Combine(Application.dataPath, "Project/Hanoi/Lighting/HDRI_HanoiDay.json");
            if (File.Exists(jsonPath))
            {
                return JsonUtility.FromJson<HanoiSkyInfo>(File.ReadAllText(jsonPath)) ?? new HanoiSkyInfo();
            }
            return new HanoiSkyInfo();
        }

        public static LightingPresetSpec GetSpec(HanoiLightingPreset preset, HanoiSkyInfo sky = null)
        {
            sky ??= LoadSkyInfo();
            Color baseHorizon = (sky.horizon != null && sky.horizon.Length >= 3)
                ? new Color(sky.horizon[0], sky.horizon[1], sky.horizon[2], 1f)
                : new Color(0.4503f, 0.4893f, 0.6034f, 1f);

            switch (preset)
            {
                case HanoiLightingPreset.GoldenHourWet:
                    return new LightingPresetSpec
                    {
                        HdriFileName = HanoiAssetPaths.HdriGoldenFileName,
                        AsphaltWetness = 0.58f,
                        SunElevationDeg = 19.5f,
                        SunAzimuthOffsetDeg = -28f,
                        SunKelvin = 4500f,
                        SunIntensityLinear = 2.85f,
                        SunIntensityGamma = 1.35f,
                        ShadowStrength = 0.80f,
                        FillIntensityLinear = 0.44f,
                        FillIntensityGamma = 0.30f,
                        FillColor = new Color(0.64f, 0.78f, 0.98f, 1f),
                        AmbientSky = new Color(0.50f, 0.58f, 0.76f, 1f),
                        AmbientEquator = new Color(0.72f, 0.62f, 0.52f, 1f),
                        AmbientGround = new Color(0.32f, 0.28f, 0.25f, 1f),
                        FogTint = new Color(0.78f, 0.69f, 0.59f, 1f),
                        FogDensity = 0.00115f,
                        SkyExposureLinear = 1.05f,
                        SkyTint = new Color(0.54f, 0.50f, 0.46f, 1f),
                        PostExposureLinear = 0.14f,
                        Contrast = 8f,
                        Saturation = 5f,
                        WhiteBalanceTemp = 10f,
                        BloomIntensity = 0.22f,
                        VignetteIntensity = 0.11f,
                        BackdropColor = new Color(0.60f, 0.54f, 0.48f, 1f)
                    };

                case HanoiLightingPreset.GoldenHour:
                    return new LightingPresetSpec
                    {
                        HdriFileName = HanoiAssetPaths.HdriGoldenFileName,
                        AsphaltWetness = 0.25f,
                        SunElevationDeg = 24f,
                        SunAzimuthOffsetDeg = -18f,
                        SunKelvin = 3900f,
                        SunIntensityLinear = 2.65f,
                        SunIntensityGamma = 1.25f,
                        ShadowStrength = 0.76f,
                        FillIntensityLinear = 0.38f,
                        FillIntensityGamma = 0.28f,
                        FillColor = new Color(0.62f, 0.76f, 0.98f, 1f),
                        AmbientSky = new Color(0.46f, 0.54f, 0.72f, 1f),
                        AmbientEquator = new Color(0.66f, 0.58f, 0.50f, 1f),
                        AmbientGround = new Color(0.32f, 0.28f, 0.25f, 1f),
                        FogTint = new Color(0.76f, 0.68f, 0.60f, 1f),
                        FogDensity = 0.00095f,
                        SkyExposureLinear = 0.95f,
                        SkyTint = new Color(0.58f, 0.49f, 0.43f, 1f),
                        PostExposureLinear = 0.12f,
                        Contrast = 6f,
                        Saturation = 2f,
                        WhiteBalanceTemp = 12f,
                        BloomIntensity = 0.24f,
                        VignetteIntensity = 0.12f,
                        BackdropColor = new Color(0.58f, 0.54f, 0.49f, 1f)
                    };

                case HanoiLightingPreset.SoftOvercast:
                    return new LightingPresetSpec
                    {
                        SunElevationDeg = 58f,
                        SunAzimuthOffsetDeg = 0f,
                        SunKelvin = 6400f,
                        SunIntensityLinear = 1.25f,
                        SunIntensityGamma = 0.72f,
                        ShadowStrength = 0.38f,
                        FillIntensityLinear = 0.48f,
                        FillIntensityGamma = 0.35f,
                        FillColor = new Color(0.84f, 0.89f, 0.96f, 1f),
                        AmbientSky = new Color(0.64f, 0.69f, 0.76f, 1f),
                        AmbientEquator = new Color(0.58f, 0.61f, 0.65f, 1f),
                        AmbientGround = new Color(0.36f, 0.36f, 0.35f, 1f),
                        FogTint = new Color(0.66f, 0.70f, 0.76f, 1f),
                        FogDensity = 0.00125f,
                        SkyExposureLinear = 1.08f,
                        SkyTint = new Color(0.50f, 0.52f, 0.55f, 1f),
                        PostExposureLinear = 0.18f,
                        Contrast = 1f,
                        Saturation = -6f,
                        WhiteBalanceTemp = -2f,
                        BloomIntensity = 0.12f,
                        VignetteIntensity = 0.08f,
                        BackdropColor = new Color(0.55f, 0.57f, 0.59f, 1f)
                    };

                default: // HanoiSoftDaylight
                    return new LightingPresetSpec
                    {
                        HdriFileName = HanoiAssetPaths.HdriFileName,
                        AsphaltWetness = 0.08f,
                        SunElevationDeg = Mathf.Clamp(sky.sun_elevation, 38f, 48f),
                        SunAzimuthOffsetDeg = 0f,
                        SunKelvin = SunKelvin,
                        SunIntensityLinear = 2.35f,
                        SunIntensityGamma = 1.12f,
                        ShadowStrength = 0.70f,
                        FillIntensityLinear = 0.34f,
                        FillIntensityGamma = 0.25f,
                        FillColor = new Color(0.72f, 0.83f, 0.98f, 1f),
                        AmbientSky = new Color(0.54f, 0.65f, 0.84f, 1f),
                        AmbientEquator = new Color(0.62f, 0.64f, 0.68f, 1f),
                        AmbientGround = new Color(0.34f, 0.33f, 0.31f, 1f),
                        FogTint = Color.Lerp(baseHorizon, new Color(0.68f, 0.73f, 0.80f, 1f), 0.35f),
                        FogDensity = FogDensity,
                        SkyExposureLinear = 1.02f,
                        SkyTint = new Color(0.50f, 0.51f, 0.53f, 1f),
                        PostExposureLinear = 0.15f,
                        Contrast = 4f,
                        Saturation = -3f,
                        WhiteBalanceTemp = 4f,
                        BloomIntensity = 0.18f,
                        VignetteIntensity = 0.10f,
                        BackdropColor = new Color(0.48f, 0.52f, 0.55f, 1f)
                    };
            }
        }

        public static Color GetHorizonBackdropColor(HanoiLightingPreset preset = HanoiLightingPreset.HanoiSoftDaylight)
        {
            return GetSpec(preset, LoadSkyInfo()).BackdropColor;
        }

        public static Vector3 ComputeSunDirection(HanoiSkyInfo sky, float elevationDeg, float azimuthOffsetDeg)
        {
            float phi = (0.5f - sky.sun_u) * 2f * Mathf.PI + azimuthOffsetDeg * Mathf.Deg2Rad;
            float el = Mathf.Clamp(elevationDeg, 12f, 80f) * Mathf.Deg2Rad;
            return new Vector3(Mathf.Cos(phi) * Mathf.Cos(el), Mathf.Sin(el), Mathf.Sin(phi) * Mathf.Cos(el)).normalized;
        }
    }
}

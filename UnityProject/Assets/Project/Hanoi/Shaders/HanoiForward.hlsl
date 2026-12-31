#ifndef HANOI_FORWARD_INCLUDED
#define HANOI_FORWARD_INCLUDED

// UniversalForward pass shared by Hanoi/Building and Hanoi/Window (URP 14 / Unity 2022.3).
// Surface comes from HanoiSurface(), which each shader defines after including this file:
//     void HanoiSurface(HanoiVaryings input, half3 viewDirWS, inout SurfaceData s)

#include "HanoiCommon.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#if defined(LOD_FADE_CROSSFADE)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
#endif

struct HanoiAttributes
{
    float4 positionOS       : POSITION;
    float3 normalOS         : NORMAL;
    float4 tangentOS        : TANGENT;
    float2 texcoord         : TEXCOORD0;
    float2 staticLightmapUV : TEXCOORD1;    // towers & procedural buildings carry FacadeUV here
    float4 houseSeedPos     : TEXCOORD2;    // optional per-house world position seed, w = 2
    half4  color            : COLOR;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct HanoiVaryings
{
    float2 uv                 : TEXCOORD0;
    float3 positionWS         : TEXCOORD1;
    float3 normalWS           : TEXCOORD2;
    half4  tangentWS          : TEXCOORD3;
    half4  color              : TEXCOORD4;
    half   fogFactor          : TEXCOORD5;
    float3 positionOS         : TEXCOORD6;
    nointerpolation float2 seed : TEXCOORD7;
    DECLARE_LIGHTMAP_OR_SH(staticLightmapUV, vertexSH, 8);
    float2 facadePos                  : TEXCOORD9;  // xy = world metres from wall centre
    nointerpolation float2 facadeHalf : TEXCOORD10; // constant half wall size (no per-pixel round() jitter)
    float4 positionCS                 : SV_POSITION;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

HanoiVaryings HanoiVertex(HanoiAttributes input)
{
    HanoiVaryings output = (HanoiVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    VertexPositionInputs vertexInput = GetVertexPositionInputs(input.positionOS.xyz);
    VertexNormalInputs normalInput = GetVertexNormalInputs(input.normalOS, input.tangentOS);

    output.uv = input.texcoord;
    output.positionWS = vertexInput.positionWS;
    output.positionOS = input.positionOS.xyz;
    output.normalWS = normalInput.normalWS;
    real sign = input.tangentOS.w * GetOddNegativeScale();
    output.tangentWS = half4(normalInput.tangentWS.xyz, sign);

    // Vertex colours are authored in sRGB; RGB = base colour, A = paint mask
    half4 c = input.color;
#if !defined(UNITY_COLORSPACE_GAMMA)
    c.rgb = SRGBToLinear(c.rgb);
#endif
    output.color = c;
    output.seed = HanoiSeeds(input.houseSeedPos);

    // Tower / procedural facade grid: FacadeUV = object metres from wall quad centre.
    float3x3 o2w = (float3x3)GetObjectToWorldMatrix();
    float3 edgeOS = float3(input.normalOS.z, 0.0, -input.normalOS.x);
    float el = length(edgeOS);
    float ku = el > 1e-3 ? length(mul(o2w, edgeOS / el)) : 1.0;
    float kv = length(mul(o2w, float3(0.0, 1.0, 0.0)));
    float2 fac = input.staticLightmapUV * float2(ku, kv);
    output.facadePos = fac;
    output.facadeHalf = abs(fac);

    output.fogFactor = ComputeFogFactor(vertexInput.positionCS.z);
    OUTPUT_LIGHTMAP_UV(input.staticLightmapUV, unity_LightmapST, output.staticLightmapUV);
    OUTPUT_SH(output.normalWS.xyz, output.vertexSH);

    output.positionCS = vertexInput.positionCS;
    return output;
}

void HanoiInitInputData(HanoiVaryings input, out InputData inputData)
{
    inputData = (InputData)0;
    inputData.positionWS = input.positionWS;
    inputData.normalWS = NormalizeNormalPerPixel(input.normalWS);
    inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
#if defined(MAIN_LIGHT_CALCULATE_SHADOWS)
    inputData.shadowCoord = TransformWorldToShadowCoord(inputData.positionWS);
#else
    inputData.shadowCoord = float4(0, 0, 0, 0);
#endif
    inputData.fogCoord = InitializeInputDataFog(float4(input.positionWS, 1.0), input.fogFactor);
    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
    inputData.bakedGI = SAMPLE_GI(input.staticLightmapUV, input.vertexSH, inputData.normalWS);
    inputData.shadowMask = SAMPLE_SHADOWMASK(input.staticLightmapUV);
}

// defined by the including shader
void HanoiSurface(HanoiVaryings input, half3 viewDirWS, inout SurfaceData s);

void HanoiFragment(
    HanoiVaryings input
    , out half4 outColor : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    HanoiClip(input.uv);
#ifdef LOD_FADE_CROSSFADE
    LODFadeCrossFade(input.positionCS);
#endif

    InputData inputData;
    HanoiInitInputData(input, inputData);

    SurfaceData s = (SurfaceData)0;
    s.albedo = input.color.rgb;
    s.alpha = 1;
    s.occlusion = 1;
    s.smoothness = _Smoothness;
    s.normalTS = half3(0, 0, 1);
    HanoiSurface(input, inputData.viewDirectionWS, s);

    if (abs(s.normalTS.x) + abs(s.normalTS.y) > 1e-4h)
    {
        half3 nWS = inputData.normalWS;
        half3 rawT = input.tangentWS.xyz;
        half tLen = length(rawT);
        half3 tWS = tLen > 1e-3h ? (rawT / tLen) : normalize(cross(abs(nWS.y) > 0.9h ? half3(0, 0, 1) : half3(0, 1, 0), nWS));
        half3 bWS = normalize(cross(nWS, tWS)) * (tLen > 1e-3h ? input.tangentWS.w : 1.0h);
        inputData.normalWS = normalize(s.normalTS.x * tWS + s.normalTS.y * bWS + s.normalTS.z * nWS);
        s.normalTS = half3(0, 0, 1);
    }

    half4 color = UniversalFragmentPBR(inputData, s);
    color.rgb = MixFog(color.rgb, inputData.fogCoord);
    color.a = 1;
    outColor = color;

#ifdef _WRITE_RENDERING_LAYERS
    outRenderingLayers = EncodeMeshRenderingLayer();
#endif
}

#endif

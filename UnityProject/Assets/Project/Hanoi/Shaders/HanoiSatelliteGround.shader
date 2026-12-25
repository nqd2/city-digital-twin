// High-clarity Multi-Chunk Esri Satellite Ground Shader with OSM RGBA Mask & Circular Fade (URP 14 / Unity 2022.3).
// - Samples unscaled z19 Esri chunk albedo with subtle 4-tap sharpening and distance-faded street micro-detail.
// - Samples shared world-aligned OSM mask (R: Road/Sidewalk, G: Park/Grass, B: Building Contact AO, A: Water).
// - Smoothly fades out beyond OSM radius into a matching world-tiled horizon backdrop color/texture.
// - Includes DepthOnly & DepthNormals passes so URP SSAO and Soft Shadows ground buildings & curbs seamlessly.
Shader "Hanoi/SatelliteGround"
{
    Properties
    {
        [MainTexture] _BaseMap ("Satellite Chunk Albedo", 2D) = "white" {}
        [MainColor] _BaseColor ("Tint", Color) = (1, 1, 1, 1)
        _Smoothness ("Smoothness", Range(0, 1)) = 0.06

        [Header(Sharpening and Street Detail)]
        _SharpenStrength ("Unsharp Mask Strength", Range(0, 0.6)) = 0.22
        _MicroDetailStrength ("Close-Up Micro Detail", Range(0, 0.35)) = 0.10
        _MicroDetailFadeDist ("Micro Detail Fade Dist (m)", Float) = 65.0

        [Header(OSM Ground Mask)]
        _OsmMaskMap ("OSM Mask (R:Road G:Park B:BldgAO A:Water)", 2D) = "black" {}
        _MaskBounds ("Mask World Bounds (minX, minZ, invW, invH)", Vector) = (-500, -500, 0.001, 0.001)
        _MaskCenterRadius ("Radial Fade (cx, cz, innerR, outerR)", Vector) = (0, 0, 368, 432)

        _ParkTintColor ("Park Vitality Tint", Color) = (0.86, 1.06, 0.80, 1)
        _ParkTintStrength ("Park Tint Strength", Range(0, 0.6)) = 0.16
        _RoadEdgeAO ("Road & Kerb Grounding AO", Range(0, 0.6)) = 0.18
        _BuildingAO ("Building Contact AO", Range(0, 0.8)) = 0.28

        [Header(Outer Horizon Backdrop)]
        _BackdropMap ("Backdrop Ground Texture", 2D) = "white" {}
        _BackdropColor ("Backdrop Color", Color) = (0.54, 0.56, 0.56, 1)
        _BackdropTiling ("Backdrop World Tiling", Float) = 0.025
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" "Queue" = "Geometry" }
        LOD 250

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex SatGroundVertex
            #pragma fragment SatGroundFragment

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float4 _BaseMap_TexelSize;
                half4  _BaseColor;
                half   _Smoothness;
                half   _SharpenStrength;
                half   _MicroDetailStrength;
                float  _MicroDetailFadeDist;
                float4 _MaskBounds;
                float4 _MaskCenterRadius;
                half4  _ParkTintColor;
                half   _ParkTintStrength;
                half   _RoadEdgeAO;
                half   _BuildingAO;
                half4  _BackdropColor;
                float  _BackdropTiling;
            CBUFFER_END

            TEXTURE2D(_BaseMap);     SAMPLER(sampler_BaseMap);
            TEXTURE2D(_OsmMaskMap);  SAMPLER(sampler_OsmMaskMap);
            TEXTURE2D(_BackdropMap); SAMPLER(sampler_BackdropMap);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 texcoord   : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float2 uv         : TEXCOORD1;
                half   fogFactor  : TEXCOORD2;
                DECLARE_LIGHTMAP_OR_SH(staticLightmapUV, vertexSH, 3);
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            float GroundHash12(float2 p)
            {
                float3 p3 = frac(float3(p.xyx) * 0.1031);
                p3 += dot(p3, p3.yzx + 33.33);
                return frac((p3.x + p3.y) * p3.z);
            }

            float GroundNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                float a = GroundHash12(i);
                float b = GroundHash12(i + float2(1.0, 0.0));
                float c = GroundHash12(i + float2(0.0, 1.0));
                float d = GroundHash12(i + float2(1.0, 1.0));
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            Varyings SatGroundVertex(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                VertexPositionInputs vtx = GetVertexPositionInputs(input.positionOS.xyz);
                o.positionCS = vtx.positionCS;
                o.positionWS = vtx.positionWS;
                o.uv = TRANSFORM_TEX(input.texcoord, _BaseMap);
                o.fogFactor = ComputeFogFactor(vtx.positionCS.z);
                OUTPUT_SH(half3(0.0, 1.0, 0.0), o.vertexSH);
                return o;
            }

            half4 SatGroundFragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                // 1. Sample crisp Esri z19 chunk + gentle 4-tap unsharp mask
                half3 centerCol = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).rgb;
                float2 ts = _BaseMap_TexelSize.xy;
                half3 blurCol = (
                    SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv + float2(ts.x, 0)).rgb +
                    SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv - float2(ts.x, 0)).rgb +
                    SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv + float2(0, ts.y)).rgb +
                    SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv - float2(0, ts.y)).rgb
                ) * 0.25h;
                half3 satAlbedo = saturate(centerCol + (centerCol - blurCol) * _SharpenStrength) * _BaseColor.rgb;

                // 2. Sample shared world-space OSM Ground Mask (seamless across chunk borders)
                float2 maskUV = (input.positionWS.xz - _MaskBounds.xy) * _MaskBounds.zw;
                float inMask = step(0.0, maskUV.x) * step(maskUV.x, 1.0) * step(0.0, maskUV.y) * step(maskUV.y, 1.0);
                half4 osmMask = SAMPLE_TEXTURE2D(_OsmMaskMap, sampler_OsmMaskMap, saturate(maskUV)) * (half)inMask;

                half roadM  = osmMask.r;
                half parkM  = osmMask.g;
                half bldgM  = osmMask.b;
                half waterM = osmMask.a;

                // 3. Apply subtle OSM-driven surface polish & contact AO
                // Park/Grass vitality boost while preserving real Esri paths & foliage texture
                satAlbedo = lerp(satAlbedo, satAlbedo * _ParkTintColor.rgb, parkM * _ParkTintStrength);

                // Subtle neutral base directly under 3D road/water + soft kerb AO along road boundary
                half roadEdge = saturate(roadM * (1.0h - roadM) * 4.0h);
                half3 neutralAsphaltBase = half3(0.18h, 0.18h, 0.19h);
                satAlbedo = lerp(satAlbedo, neutralAsphaltBase, roadM * 0.45h);
                satAlbedo = lerp(satAlbedo, half3(0.08h, 0.15h, 0.14h), waterM * 0.65h);

                // Distance-faded tactile micro-detail at street level
                float camDist = length(_WorldSpaceCameraPos.xyz - input.positionWS);
                half detailMask = (half)saturate(1.0 - camDist / max(_MicroDetailFadeDist, 1.0));
                float n1 = GroundNoise(input.positionWS.xz * 1.8);
                float n2 = GroundNoise(input.positionWS.xz * 6.5);
                half grain = (half)((n1 * 0.6 + n2 * 0.4 - 0.5) * 2.0);
                satAlbedo = saturate(satAlbedo * (1.0h + grain * _MicroDetailStrength * detailMask));

                // Ground contact occlusion (building footprint halo + road kerb seam)
                half osmOcclusion = 1.0h;
                osmOcclusion *= (1.0h - bldgM * _BuildingAO);
                osmOcclusion *= (1.0h - roadEdge * _RoadEdgeAO);
                satAlbedo *= lerp(1.0h, 0.86h, bldgM * _BuildingAO);

                // 4. Outer circular fade mask into seamless horizon backdrop
                float distFromCenter = length(input.positionWS.xz - _MaskCenterRadius.xy);
                half radialFade = (half)smoothstep(_MaskCenterRadius.z, _MaskCenterRadius.w, distFromCenter);

                half3 backdropSample = SAMPLE_TEXTURE2D(_BackdropMap, sampler_BackdropMap, input.positionWS.xz * _BackdropTiling).rgb;
                half3 backdropAlbedo = backdropSample * _BackdropColor.rgb;

                half3 finalAlbedo = lerp(satAlbedo, backdropAlbedo, radialFade);
                half finalOcclusion = lerp(osmOcclusion, 1.0h, radialFade);

                // 5. URP 14 PBR Lighting (Soft Shadows + Sky Bounce Fill + SSAO + Atmospheric Fog)
                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.normalWS = half3(0.0h, 1.0h, 0.0h);
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
            #if defined(MAIN_LIGHT_CALCULATE_SHADOWS)
                inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
            #else
                inputData.shadowCoord = float4(0, 0, 0, 0);
            #endif
                inputData.fogCoord = InitializeInputDataFog(float4(input.positionWS, 1.0), input.fogFactor);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                inputData.bakedGI = SAMPLE_GI(input.staticLightmapUV, input.vertexSH, inputData.normalWS);

                SurfaceData s = (SurfaceData)0;
                s.albedo = finalAlbedo;
                s.alpha = 1.0h;
                s.metallic = 0.0h;
                s.smoothness = _Smoothness;
                s.occlusion = finalOcclusion;
                s.normalTS = half3(0.0h, 0.0h, 1.0h);

                half4 col = UniversalFragmentPBR(inputData, s);
                col.rgb = MixFog(col.rgb, inputData.fogCoord);
                col.a = 1.0h;
                return col;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull Back

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex DepthOnlyVertex
            #pragma fragment DepthOnlyFragment
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes { float4 positionOS : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID UNITY_VERTEX_OUTPUT_STEREO };

            Varyings DepthOnlyVertex(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                return o;
            }

            half DepthOnlyFragment(Varyings input) : SV_Target { return input.positionCS.z; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex DepthNormalsVertex
            #pragma fragment DepthNormalsFragment
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes { float4 positionOS : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID UNITY_VERTEX_OUTPUT_STEREO };

            Varyings DepthNormalsVertex(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                return o;
            }

            half4 DepthNormalsFragment(Varyings input) : SV_Target
            {
                return half4(NormalizeNormalPerPixel(half3(0.0h, 1.0h, 0.0h)), 0.0h);
            }
            ENDHLSL
        }
    }

    FallBack "Universal Render Pipeline/Lit"
}

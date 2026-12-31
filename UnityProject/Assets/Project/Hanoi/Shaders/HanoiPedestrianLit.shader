// URP Lit PBR shader for rigged PS2 Vietnamese pedestrians with skin-safe per-instance
// shirt and pants recoloring via MaterialPropertyBlock (0 runtime material copies).
Shader "Hanoi/PedestrianLit"
{
    Properties
    {
        [MainTexture] _BaseMap ("Albedo", 2D) = "white" {}
        [MainColor] _BaseColor ("Base Color", Color) = (1, 1, 1, 1)
        _Metallic ("Metallic", Range(0, 1)) = 0.0
        _Smoothness ("Smoothness", Range(0, 1)) = 0.16
        _ShirtColor ("Shirt Override (A = strength)", Color) = (1, 1, 1, 0)
        _PantsColor ("Pants Override (A = strength)", Color) = (1, 1, 1, 0)
        _FootY ("World Foot Y", Float) = 0.0
        _WaistY ("Relative Waist Y (m)", Float) = 0.90
        _NeckY ("Relative Neck Y (m)", Float) = 1.40
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" "Queue" = "Geometry" }
        LOD 300

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4  _BaseColor;
            half4  _ShirtColor;
            half4  _PantsColor;
            half   _Metallic;
            half   _Smoothness;
            float  _FootY;
            float  _WaistY;
            float  _NeckY;
        CBUFFER_END

        TEXTURE2D(_BaseMap);
        SAMPLER(sampler_BaseMap);
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex PedVert
            #pragma fragment PedFrag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float2 uv         : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float3 normalWS   : TEXCOORD2;
                half   fogFactor  : TEXCOORD3;
                DECLARE_LIGHTMAP_OR_SH(staticLightmapUV, vertexSH, 4);
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings PedVert(Attributes i)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                VertexPositionInputs posIn = GetVertexPositionInputs(i.positionOS.xyz);
                o.uv = TRANSFORM_TEX(i.uv, _BaseMap);
                o.positionWS = posIn.positionWS;
                o.normalWS = TransformObjectToWorldNormal(i.normalOS);
                o.fogFactor = ComputeFogFactor(posIn.positionCS.z);
                OUTPUT_SH(o.normalWS, o.vertexSH);
                o.positionCS = posIn.positionCS;
                return o;
            }

            half ComputeClothingProtectionMask(half3 srgb)
            {
                // Protect bare skin (hands/arms/neck) and very dark hair/belts/outlines.
                half luma = dot(srgb, half3(0.299h, 0.587h, 0.114h));
                half notDark = smoothstep(0.08h, 0.16h, luma);

                half rg = srgb.r - srgb.g;
                half gb = srgb.g - srgb.b;
                half rb = srgb.r - srgb.b;
                half isWarmSkin =
                    smoothstep(0.36h, 0.48h, srgb.r) *
                    smoothstep(0.20h, 0.30h, srgb.g) *
                    smoothstep(0.02h, 0.07h, rg) *
                    (1.0h - smoothstep(0.22h, 0.32h, rg)) *
                    smoothstep(0.02h, 0.06h, gb) *
                    smoothstep(0.06h, 0.14h, rb) *
                    (1.0h - smoothstep(0.38h, 0.50h, rb));

                return notDark * (1.0h - isWarmSkin);
            }

            half4 PedFrag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                half3 texLin = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).rgb * _BaseColor.rgb;
                half3 albedo = texLin;

                if (_ShirtColor.a > 0.005h || _PantsColor.a > 0.005h)
                {
                    #if defined(UNITY_COLORSPACE_GAMMA)
                        half3 srgb = texLin;
                    #else
                        half3 srgb = LinearToSRGB(max(texLin, 0.0h));
                    #endif

                    half clothMask = ComputeClothingProtectionMask(srgb);
                    half luma = dot(srgb, half3(0.299h, 0.587h, 0.114h));
                    half shade = saturate(luma * 1.35h + 0.18h);

                    float relY = i.positionWS.y - _FootY;
                    half shirtBand =
                        smoothstep(_WaistY - 0.05, _WaistY + 0.05, relY) *
                        (1.0h - smoothstep(_NeckY - 0.05, _NeckY + 0.05, relY));
                    half pantsBand =
                        smoothstep(0.08, 0.16, relY) *
                        (1.0h - smoothstep(_WaistY - 0.05, _WaistY + 0.05, relY));

                    half shirtBlend = saturate(shirtBand * clothMask * _ShirtColor.a);
                    half pantsBlend = saturate(pantsBand * clothMask * _PantsColor.a);

                    albedo = lerp(albedo, _ShirtColor.rgb * shade, shirtBlend);
                    albedo = lerp(albedo, _PantsColor.rgb * shade, pantsBlend);
                }

                InputData inputData = (InputData)0;
                inputData.positionWS = i.positionWS;
                inputData.normalWS = NormalizeNormalPerPixel(i.normalWS);
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.positionWS);
                #if defined(MAIN_LIGHT_CALCULATE_SHADOWS)
                    inputData.shadowCoord = TransformWorldToShadowCoord(i.positionWS);
                #else
                    inputData.shadowCoord = float4(0, 0, 0, 0);
                #endif
                inputData.fogCoord = InitializeInputDataFog(float4(i.positionWS, 1.0), i.fogFactor);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                inputData.bakedGI = SAMPLE_GI(i.staticLightmapUV, i.vertexSH, inputData.normalWS);

                SurfaceData s = (SurfaceData)0;
                s.albedo = albedo;
                s.metallic = _Metallic;
                s.smoothness = _Smoothness;
                s.normalTS = half3(0, 0, 1);
                s.emission = half3(0, 0, 0);
                s.occlusion = 1.0h;
                s.alpha = 1.0h;

                half4 col = UniversalFragmentPBR(inputData, s);
                col.rgb = MixFog(col.rgb, inputData.fogCoord);
                return col;
            }
            ENDHLSL
        }

        // Primed opaque draws require matching depth. Without it only the separate
        // URP/Lit accessories survive the depth test, leaving floating backpacks.
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull Back

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex DepthOnlyVertex
            #pragma fragment DepthOnlyFragment
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex DepthNormalsVertex
            #pragma fragment DepthNormalsFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/CommonMaterial.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthNormalsPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On ZTest LEqual ColorMask 0 Cull Back
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex SV
            #pragma fragment SF
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/CommonMaterial.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float3 _LightPosition;
            struct A { float4 p : POSITION; float3 n : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct O { float4 p : SV_POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            O SV(A i)
            {
                O o; UNITY_SETUP_INSTANCE_ID(i); UNITY_TRANSFER_INSTANCE_ID(i, o);
                float3 posWS = TransformObjectToWorld(i.p.xyz);
                float3 normWS = TransformObjectToWorldNormal(i.n);
                #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                    float3 ld = normalize(_LightPosition - posWS);
                #else
                    float3 ld = _LightDirection;
                #endif
                o.p = TransformWorldToHClip(ApplyShadowBias(posWS, normWS, ld));
                #if UNITY_REVERSED_Z
                    o.p.z = min(o.p.z, UNITY_NEAR_CLIP_VALUE);
                #else
                    o.p.z = max(o.p.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                return o;
            }
            half4 SF(O i) : SV_Target { return 0; }
            ENDHLSL
        }
    }
    Fallback "Universal Render Pipeline/Lit"
}

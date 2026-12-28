// URP Lit PBR shader for Vietnamese asphalt roads with Poly Haven Albedo/Normal/Smoothness
// plus procedural world-space dampness & puddle specular reflections (inspired by post-rain Saigon/Hanoi streets).
Shader "Hanoi/RoadWetPBR"
{
    Properties
    {
        [MainTexture] _BaseMap ("Asphalt Albedo", 2D) = "white" {}
        [MainColor] _BaseColor ("Base Color", Color) = (0.46, 0.47, 0.49, 1)
        [Normal] _BumpMap ("Asphalt Normal", 2D) = "bump" {}
        _BumpScale ("Normal Scale", Range(0, 2)) = 0.65
        _MetallicGlossMap ("Metallic (R) Smoothness (A)", 2D) = "white" {}
        _Smoothness ("Dry Smoothness", Range(0, 1)) = 0.30
        _Wetness ("Post-Rain Wetness / Puddle Coverage", Range(0, 1)) = 0.58
        _PuddleScale ("Puddle World Frequency", Range(0.01, 0.5)) = 0.085
        _WearStrength ("Macro Tire Wear Variation", Range(0, 1)) = 0.28
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" "Queue" = "Geometry" }
        LOD 300

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4  _BaseColor;
            half   _BumpScale;
            half   _Smoothness;
            half   _Wetness;
            half   _PuddleScale;
            half   _WearStrength;
        CBUFFER_END

        TEXTURE2D(_BaseMap);          SAMPLER(sampler_BaseMap);
        TEXTURE2D(_BumpMap);          SAMPLER(sampler_BumpMap);
        TEXTURE2D(_MetallicGlossMap); SAMPLER(sampler_MetallicGlossMap);

        float RoadHash12(float2 p)
        {
            float3 p3 = frac(p.xyx * 0.1031);
            p3 += dot(p3, p3.yzx + 33.33);
            return frac((p3.x + p3.y) * p3.z);
        }

        float RoadNoise(float2 p)
        {
            float2 i = floor(p), f = frac(p);
            float2 u = f * f * (3.0 - 2.0 * f);
            float a = RoadHash12(i), b = RoadHash12(i + float2(1, 0));
            float c = RoadHash12(i + float2(0, 1)), d = RoadHash12(i + float2(1, 1));
            return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
        }

        float RoadFbm(float2 p)
        {
            float v = RoadNoise(p) * 0.55;
            v += RoadNoise(p * 2.13 + 7.3) * 0.30;
            v += RoadNoise(p * 4.41 + 19.1) * 0.15;
            return v;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex RoadVert
            #pragma fragment RoadFrag

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile _ _FORWARD_PLUS
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 tangentOS  : TANGENT;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float2 uv         : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float3 normalWS   : TEXCOORD2;
                half4  tangentWS  : TEXCOORD3;
                half   fogFactor  : TEXCOORD4;
                DECLARE_LIGHTMAP_OR_SH(staticLightmapUV, vertexSH, 5);
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings RoadVert(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                VertexPositionInputs posIn = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs normIn = GetVertexNormalInputs(input.normalOS, input.tangentOS);
                o.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                o.positionWS = posIn.positionWS;
                o.normalWS = normIn.normalWS;
                o.tangentWS = half4(normIn.tangentWS.xyz, input.tangentOS.w * GetOddNegativeScale());
                o.fogFactor = ComputeFogFactor(posIn.positionCS.z);
                OUTPUT_SH(o.normalWS.xyz, o.vertexSH);
                o.positionCS = posIn.positionCS;
                return o;
            }

            half4 RoadFrag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                // World-space tiling keeps scale crisp across ribbons & junction slabs
                float2 wuv = input.positionWS.xz * _BaseMap_ST.xy;
                half3 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, wuv).rgb * _BaseColor.rgb;
                half4 ms = SAMPLE_TEXTURE2D(_MetallicGlossMap, sampler_MetallicGlossMap, wuv);
                half3 nTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, wuv), _BumpScale);

                // Macro tire wear & damp puddle patches
                float macroWear = RoadFbm(input.positionWS.xz * 0.045);
                albedo *= lerp(1.0h - _WearStrength * 0.35h, 1.0h + _WearStrength * 0.25h, macroWear);

                float puddleNoise = RoadFbm(input.positionWS.xz * _PuddleScale + 13.7);
                float dampMask = smoothstep(0.58 - _Wetness * 0.42, 0.78 - _Wetness * 0.36, puddleNoise) * saturate(_Wetness * 1.25);
                float puddleCore = smoothstep(0.72 - _Wetness * 0.32, 0.84 - _Wetness * 0.28, puddleNoise) * saturate(_Wetness * 1.1);

                // Wet asphalt darkens subtly and catches crisp sky/sun reflections in puddle cores
                albedo *= lerp(1.0h, 0.78h, dampMask);
                half drySmooth = saturate(ms.a * _Smoothness);
                half smoothness = lerp(drySmooth, 0.76h, dampMask);
                smoothness = lerp(smoothness, 0.95h, puddleCore);

                // Flatten micro-normals inside standing puddle water for clean sky/sun reflection
                nTS = normalize(lerp(nTS, half3(0, 0, 1), puddleCore * 0.94h));

                half3 nWS = NormalizeNormalPerPixel(input.normalWS);
                half3 rawT = input.tangentWS.xyz;
                half tLen = length(rawT);
                half3 tWS = tLen > 1e-3h ? (rawT / tLen) : normalize(cross(abs(nWS.y) > 0.9h ? half3(0, 0, 1) : half3(0, 1, 0), nWS));
                half3 bWS = normalize(cross(nWS, tWS)) * (tLen > 1e-3h ? input.tangentWS.w : 1.0h);
                half3 finalNormalWS = normalize(nTS.x * tWS + nTS.y * bWS + nTS.z * nWS);

                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.normalWS = finalNormalWS;
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                #if defined(MAIN_LIGHT_CALCULATE_SHADOWS)
                    inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                #else
                    inputData.shadowCoord = float4(0, 0, 0, 0);
                #endif
                inputData.fogCoord = InitializeInputDataFog(float4(input.positionWS, 1.0), input.fogFactor);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                inputData.bakedGI = SAMPLE_GI(input.staticLightmapUV, input.vertexSH, finalNormalWS);

                // Grazing-angle wet sky reflection lift so damp patches catch warm horizon light
                half ndotv = saturate(dot(finalNormalWS, inputData.viewDirectionWS));
                half fresnel = pow(1.0h - ndotv, 4.0h);
                half3 skyGlint = lerp(half3(0.55, 0.62, 0.72), half3(0.95, 0.78, 0.56), fresnel) * (dampMask * 0.16h + puddleCore * 0.34h) * fresnel;

                SurfaceData s = (SurfaceData)0;
                s.albedo = albedo;
                s.metallic = 0.0h;
                s.smoothness = smoothness;
                s.normalTS = half3(0, 0, 1);
                s.emission = skyGlint;
                s.occlusion = 1.0h;
                s.alpha = 1.0h;

                half4 col = UniversalFragmentPBR(inputData, s);
                col.rgb = MixFog(col.rgb, inputData.fogCoord);
                return col;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On ColorMask R Cull Back
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex V
            #pragma fragment F
            #pragma multi_compile_instancing
            struct A { float4 p : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct O { float4 p : SV_POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            O V(A i) { O o; UNITY_SETUP_INSTANCE_ID(i); UNITY_TRANSFER_INSTANCE_ID(i, o); o.p = TransformObjectToHClip(i.p.xyz); return o; }
            half4 F(O i) : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On Cull Back
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex V
            #pragma fragment F
            #pragma multi_compile_instancing
            struct A { float4 p : POSITION; float3 n : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct O { float4 p : SV_POSITION; float3 n : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            O V(A i) { O o; UNITY_SETUP_INSTANCE_ID(i); UNITY_TRANSFER_INSTANCE_ID(i, o); o.p = TransformObjectToHClip(i.p.xyz); o.n = TransformObjectToWorldNormal(i.n); return o; }
            half4 F(O i) : SV_Target { return half4(NormalizeNormalPerPixel(i.n), 0); }
            ENDHLSL
        }
    }
    Fallback "Universal Render Pipeline/Lit"
}

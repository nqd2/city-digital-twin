// Animated URP 14 Water Shader for OSM2Unity Hanoi Lakes, Ponds, Rivers, and Canals.
// Samples dual-scrolling wave normal maps and reflects the scene skybox (HDRI_HanoiDay) via UniversalFragmentPBR.
Shader "Hanoi/Water"
{
    Properties
    {
        _NormalMap ("Wave Normal Map", 2D) = "bump" {}
        _ShallowColor ("Shallow / Shore Color", Color) = (0.14, 0.34, 0.28, 1)
        _DeepColor ("Deep Water Color", Color) = (0.06, 0.21, 0.19, 1)
        _NormalScale ("Wave Strength", Range(0, 2)) = 0.45
        _WaveTiling ("World Ripple Tiling", Float) = 0.065
        _WaveSpeedA ("Wave Speed A (XY)", Vector) = (0.015, 0.010, 0, 0)
        _WaveSpeedB ("Wave Speed B (XY)", Vector) = (-0.012, 0.014, 0, 0)
        _Smoothness ("Smoothness", Range(0, 1)) = 0.90
        _FresnelPower ("Fresnel Power", Range(1, 8)) = 3.8
        _ReflectionBoost ("Fresnel Sky Tint", Range(0, 1)) = 0.28
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" "Queue" = "Geometry" }
        LOD 200

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex WaterVertex
            #pragma fragment WaterFragment

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _NormalMap_ST;
                half4 _ShallowColor;
                half4 _DeepColor;
                half _NormalScale;
                float _WaveTiling;
                float4 _WaveSpeedA;
                float4 _WaveSpeedB;
                half _Smoothness;
                half _FresnelPower;
                half _ReflectionBoost;
            CBUFFER_END

            TEXTURE2D(_NormalMap); SAMPLER(sampler_NormalMap);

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
                half   fogFactor  : TEXCOORD1;
                DECLARE_LIGHTMAP_OR_SH(staticLightmapUV, vertexSH, 2);
                float2 uv         : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings WaterVertex(Attributes input)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                VertexPositionInputs vtx = GetVertexPositionInputs(input.positionOS.xyz);
                o.positionCS = vtx.positionCS;
                o.positionWS = vtx.positionWS;
                o.uv = input.texcoord;
                o.fogFactor = ComputeFogFactor(vtx.positionCS.z);
                OUTPUT_SH(half3(0.0, 1.0, 0.0), o.vertexSH);
                return o;
            }

            half4 WaterFragment(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float2 wuvA = input.positionWS.xz * _WaveTiling + _WaveSpeedA.xy * _Time.y;
                float2 wuvB = input.positionWS.xz * (_WaveTiling * 1.47) + _WaveSpeedB.xy * _Time.y;

                half3 nA = UnpackNormalScale(SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, wuvA), _NormalScale);
                half3 nB = UnpackNormalScale(SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, wuvB), _NormalScale);
                half3 nWS = normalize(half3(nA.x + nB.x, 1.0, nA.y + nB.y));

                half3 viewDirWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                half ndotv = saturate(dot(nWS, viewDirWS));
                half fresnel = pow(1.0h - ndotv, _FresnelPower);

                // Subtle organic color modulation across surface + shallow shore gradient in uv.x
                float macro = sin(input.positionWS.x * 0.037) * cos(input.positionWS.z * 0.041) * 0.5 + 0.5;
                half3 waterCol = lerp(_DeepColor.rgb, _ShallowColor.rgb, saturate(0.35 + 0.35 * macro + input.uv.x * 0.45));
                waterCol = lerp(waterCol, _ShallowColor.rgb * 1.15h + half3(0.05, 0.08, 0.09), fresnel * _ReflectionBoost);

                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.normalWS = nWS;
                inputData.viewDirectionWS = viewDirWS;
                #if defined(MAIN_LIGHT_CALCULATE_SHADOWS)
                    inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                #else
                    inputData.shadowCoord = float4(0, 0, 0, 0);
                #endif
                inputData.fogCoord = InitializeInputDataFog(float4(input.positionWS, 1.0), input.fogFactor);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                inputData.bakedGI = SAMPLE_GI(input.staticLightmapUV, input.vertexSH, nWS);

                SurfaceData surfaceData = (SurfaceData)0;
                surfaceData.albedo = waterCol;
                surfaceData.metallic = 0.05h;
                surfaceData.specular = half3(0.25, 0.25, 0.25);
                surfaceData.smoothness = _Smoothness;
                surfaceData.normalTS = half3(0, 0, 1);
                surfaceData.occlusion = 1.0h;
                surfaceData.alpha = 1.0h;

                half4 col = UniversalFragmentPBR(inputData, surfaceData);
                col.rgb = MixFog(col.rgb, inputData.fogCoord);
                col.a = 1.0h;
                return col;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On Cull Back
            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex DepthNormalsVertex
            #pragma fragment DepthNormalsFragment
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/CommonMaterial.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthNormalsPass.hlsl"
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
            #pragma vertex DepthVtx
            #pragma fragment DepthFrag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attr { float4 positionOS : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Vary { float4 positionCS : SV_POSITION; UNITY_VERTEX_OUTPUT_STEREO };

            Vary DepthVtx(Attr i)
            {
                Vary o = (Vary)0;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(i.positionOS.xyz);
                return o;
            }
            half DepthFrag(Vary i) : SV_TARGET { return 0; }
            ENDHLSL
        }
    }
    FallBack "Universal Render Pipeline/Lit"
}

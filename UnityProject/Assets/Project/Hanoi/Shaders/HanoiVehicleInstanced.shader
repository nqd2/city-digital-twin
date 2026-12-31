// GPU-instanced URP Lit PBR shader for normalized 3D Vietnamese traffic vehicles.
// Vertex Color + UV PBR contract (baked from Sculta multi-material GLBs):
//   COLOR.rgb -> sRGB base color (for non-paint parts and emissive light tint)
//   COLOR.a >= 0.5 -> paintable automotive body panels (tinted per-instance by _BaseColor)
//   COLOR.a <  0.5 -> fixed details OR rider tint zones encoded in TEXCOORD1.y:
//                     0.0 = fixed details (skin, jeans, chrome, inox, glass, plates, lights, bus red/white)
//                     0.5 = motorbike rider jacket/shirt (tinted per-instance by _RiderColor)
//                     1.0 = motorbike rider helmet       (tinted per-instance by _HelmetColor)
//   TEXCOORD0 = (metallic, smoothness)       [when uv0.x + uv0.y > 0.001]
//   TEXCOORD1 = (emissiveStrength, tintZone) [exact glow for lights/LED board + rider tint zone]
Shader "Traffic/VehicleInstanced"
{
    Properties
    {
        [MainColor] _BaseColor ("Body Paint Color", Color) = (0.85, 0.87, 0.90, 1)
        _RiderColor ("Rider Jacket Color", Color) = (0.16, 0.42, 0.46, 1)
        _HelmetColor ("Rider Helmet Color", Color) = (0.12, 0.14, 0.18, 1)
        _BodyMetallic ("Body Paint Metallic", Range(0, 1)) = 0.42
        _BodySmoothness ("Body Paint Smoothness", Range(0, 1)) = 0.84
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" "Queue" = "Geometry" }
        LOD 300

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half  _BodyMetallic;
            half  _BodySmoothness;
        CBUFFER_END

        UNITY_INSTANCING_BUFFER_START(Props)
            UNITY_DEFINE_INSTANCED_PROP(half4, _BaseColor)
            UNITY_DEFINE_INSTANCED_PROP(half4, _RiderColor)
            UNITY_DEFINE_INSTANCED_PROP(half4, _HelmetColor)
        UNITY_INSTANCING_BUFFER_END(Props)

        #ifdef UNITY_PROCEDURAL_INSTANCING_ENABLED
        struct GpuVehicleData
        {
            float4x4 localToWorld;
            float4x4 worldToLocal;
            float4   baseColor;
            float4   riderColor;
            float4   helmetColor;
        };
        StructuredBuffer<GpuVehicleData> _GpuVehicleData;
        StructuredBuffer<uint> _GpuVisibleIndices;
        uint _GpuVisibleOffset;

        void HanoiSetupVehicleIndirect()
        {
            uint payloadIdx = _GpuVisibleIndices[_GpuVisibleOffset + unity_InstanceID];
            GpuVehicleData vd = _GpuVehicleData[payloadIdx];
            unity_ObjectToWorld = vd.localToWorld;
            unity_WorldToObject = vd.worldToLocal;
        }
        #endif
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex VehVert
            #pragma fragment VehFrag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:HanoiSetupVehicleIndirect

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                half4  color      : COLOR;
                float2 uv0        : TEXCOORD0;
                float2 uv1        : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                half4  color      : TEXCOORD2;
                half4  pbrParams  : TEXCOORD3; // x=metallic, y=smoothness, z=emissiveStrength, w=hasBakedPbr
                half2  fogAndZone : TEXCOORD4; // x=fogFactor, y=tintZone (0=fixed, 0.5=jacket, 1.0=helmet)
                DECLARE_LIGHTMAP_OR_SH(staticLightmapUV, vertexSH, 5);
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings VehVert(Attributes i)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                VertexPositionInputs posIn = GetVertexPositionInputs(i.positionOS.xyz);
                o.positionWS = posIn.positionWS;
                o.normalWS = TransformObjectToWorldNormal(i.normalOS);
                half4 vc = i.color;
                #if !defined(UNITY_COLORSPACE_GAMMA)
                    vc.rgb = SRGBToLinear(vc.rgb);
                #endif
                o.color = vc;
                half hasBaked = step(0.001h, (half)(i.uv0.x + i.uv0.y));
                o.pbrParams = half4(saturate((half)i.uv0.x), saturate((half)i.uv0.y), max(0.0h, (half)i.uv1.x), hasBaked);
                o.fogAndZone = half2(ComputeFogFactor(posIn.positionCS.z), saturate((half)i.uv1.y));
                OUTPUT_SH(o.normalWS, o.vertexSH);
                o.positionCS = posIn.positionCS;
                return o;
            }

            half4 VehFrag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                #ifdef UNITY_PROCEDURAL_INSTANCING_ENABLED
                    uint _vIdx = _GpuVisibleIndices[_GpuVisibleOffset + unity_InstanceID];
                    GpuVehicleData _vd = _GpuVehicleData[_vIdx];
                    half4 baseColor   = (half4)_vd.baseColor;
                    half4 riderColor  = (half4)_vd.riderColor;
                    half4 helmetColor = (half4)_vd.helmetColor;
                #else
                    half4 baseColor   = UNITY_ACCESS_INSTANCED_PROP(Props, _BaseColor);
                    half4 riderColor  = UNITY_ACCESS_INSTANCED_PROP(Props, _RiderColor);
                    half4 helmetColor = UNITY_ACCESS_INSTANCED_PROP(Props, _HelmetColor);
                #endif

                half isPaint = step(0.5h, i.color.a);
                half hasBaked = i.pbrParams.w;
                half tintZone = i.fogAndZone.y;

                half3 albedo;
                half metallic;
                half smoothness;
                half3 emission;

                if (hasBaked > 0.5h)
                {
                    // Exact Sculta PBR: body_paint adopts per-instance _BaseColor; rider jacket & helmet
                    // adopt per-instance _RiderColor / _HelmetColor; all other parts keep exact baked colors.
                    half isJacket = (1.0h - isPaint) * step(0.25h, tintZone) * step(tintZone, 0.75h);
                    half isHelmet = (1.0h - isPaint) * step(0.75h, tintZone);

                    albedo = lerp(i.color.rgb, baseColor.rgb, isPaint);
                    albedo = lerp(albedo, riderColor.rgb, isJacket * step(0.01h, riderColor.a));
                    albedo = lerp(albedo, helmetColor.rgb, isHelmet * step(0.01h, helmetColor.a));

                    metallic = i.pbrParams.x;
                    smoothness = i.pbrParams.y;
                    emission = i.color.rgb * (i.pbrParams.z * 1.45h);
                }
                else
                {
                    // Legacy fallback for unit box / unbaked meshes
                    albedo = lerp(i.color.rgb, i.color.rgb * baseColor.rgb, isPaint);
                    half lum = dot(i.color.rgb, half3(0.3, 0.59, 0.11));
                    half isHeadlight = (1.0h - isPaint) * step(0.72h, lum);
                    half isTaillight = (1.0h - isPaint) * step(0.42h, i.color.r - max(i.color.g, i.color.b));
                    half isGlass = (1.0h - isPaint) * step(0.015h, i.color.b - i.color.r) * step(lum, 0.12h);
                    metallic = isPaint * _BodyMetallic + isGlass * 0.12h;
                    smoothness = isPaint * _BodySmoothness + isGlass * 0.94h + (1.0h - isPaint) * (1.0h - isGlass) * 0.18h;
                    emission = isHeadlight * half3(1.15, 1.08, 0.86) + isTaillight * half3(1.35, 0.08, 0.06);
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
                inputData.fogCoord = InitializeInputDataFog(float4(i.positionWS, 1.0), i.fogAndZone.x);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                inputData.bakedGI = SAMPLE_GI(i.staticLightmapUV, i.vertexSH, inputData.normalWS);

                SurfaceData s = (SurfaceData)0;
                s.albedo = albedo;
                s.metallic = metallic;
                s.smoothness = smoothness;
                s.normalTS = half3(0, 0, 1);
                s.emission = emission;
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
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On ZTest LEqual ColorMask 0 Cull Back
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex SV
            #pragma fragment SF
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:HanoiSetupVehicleIndirect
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

        // SSAO selects DepthNormals instead of DepthOnly. Depth priming requires
        // exactly the same visible-index lookup and transform as ForwardLit.
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On Cull Back
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthNormalsVertex
            #pragma fragment DepthNormalsFragment
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:HanoiSetupVehicleIndirect
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/CommonMaterial.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthNormalsPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On ColorMask R Cull Back
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DV
            #pragma fragment DF
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:HanoiSetupVehicleIndirect
            struct A { float4 p : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct O { float4 p : SV_POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            O DV(A i)
            {
                O o; UNITY_SETUP_INSTANCE_ID(i); UNITY_TRANSFER_INSTANCE_ID(i, o);
                o.p = TransformObjectToHClip(i.p.xyz);
                return o;
            }
            half4 DF(O i) : SV_Target { return 0; }
            ENDHLSL
        }
    }
    Fallback "Universal Render Pipeline/Lit"
}

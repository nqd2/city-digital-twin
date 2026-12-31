Shader "Hanoi/VolumetricSun"
{
    Properties
    {
        _SunTint ("Sun Shaft Tint", Color) = (1.0, 0.78, 0.48, 1.0)
        _Intensity ("Shaft Intensity", Range(0, 1)) = 0.22
        _Density ("Radial Density", Range(0.2, 1.5)) = 0.88
        _Decay ("Radial Decay", Range(0.85, 0.99)) = 0.94
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent+200" }
        Cull Off
        ZWrite Off
        ZTest Always
        Blend One One

        Pass
        {
            Name "HanoiVolumetricSun"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _SunTint;
                half  _Intensity;
                half  _Density;
                half  _Decay;
            CBUFFER_END

            float _HanoiVolumetricSteps;
            float _HanoiVolumetricIntensity;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv         : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 screenPos  : TEXCOORD0;
                float3 rayWS      : TEXCOORD1;
            };

            Varyings Vert(Attributes i)
            {
                Varyings o;
                // Camera-attached near-plane quad: project directly into clip space
                VertexPositionInputs posIn = GetVertexPositionInputs(i.positionOS.xyz);
                o.positionCS = posIn.positionCS;
                o.screenPos = ComputeScreenPos(posIn.positionCS);
                o.rayWS = posIn.positionWS - _WorldSpaceCameraPos;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float intensity = _HanoiVolumetricIntensity > 0.0001 ? _HanoiVolumetricIntensity : (float)_Intensity;
                if (intensity <= 0.001) return half4(0, 0, 0, 0);

                float2 screenUV = i.screenPos.xy / max(i.screenPos.w, 1e-5);
                Light mainLight = GetMainLight();
                float3 sunDir = normalize(mainLight.direction);
                float3 viewDir = normalize(i.rayWS);

                // Forward Mie phase (strongest when looking toward late-afternoon sun)
                float sunDot = dot(viewDir, sunDir);
                float forwardMask = smoothstep(-0.15, 0.92, sunDot);
                if (forwardMask <= 0.001) return half4(0, 0, 0, 0);

                // Project sun world direction to screen UV
                float4 sunClip = TransformWorldToHClip(_WorldSpaceCameraPos + sunDir * 500.0);
                float2 sunUV = (sunClip.xy / max(abs(sunClip.w), 1e-4)) * 0.5 + 0.5;
                #if UNITY_UV_STARTS_AT_TOP
                    sunUV.y = 1.0 - sunUV.y;
                #endif

                int steps = clamp((int)(_HanoiVolumetricSteps > 1.0 ? _HanoiVolumetricSteps : 12.0), 8, 28);
                float2 deltaUV = (screenUV - sunUV) * ((float)_Density / (float)steps);
                // Clamp step length when sun is far off-screen so rays stay smooth
                float maxStep = 0.045;
                float stepLen = length(deltaUV);
                if (stepLen > maxStep) deltaUV *= (maxStep / stepLen);

                // Interleaved gradient noise jitter to eliminate banding at 12 steps
                float jitter = frac(52.9829189 * frac(dot(i.positionCS.xy, float2(0.06711056, 0.00583715))));
                float2 uv = screenUV - deltaUV * jitter;

                float accum = 0.0;
                float illum = 1.0;
                [loop]
                for (int s = 0; s < steps; s++)
                {
                    uv -= deltaUV;
                    if (uv.x >= 0.0 && uv.x <= 1.0 && uv.y >= 0.0 && uv.y <= 1.0)
                    {
                        float rawDepth = SampleSceneDepth(uv);
                        float eyeDepth = LinearEyeDepth(rawDepth, _ZBufferParams);
                        // Sky / distant haze lets warm sunlight stream through tree crowns & building gaps
                        float openSky = smoothstep(55.0, 220.0, eyeDepth);
                        accum += openSky * illum;
                    }
                    illum *= (float)_Decay;
                }
                accum /= (float)steps;

                // Soft atmospheric Mie halo + radial shaft contribution
                float mie = pow(saturate(sunDot), 6.0) * 0.45 + pow(saturate(sunDot), 2.0) * 0.18;
                float shaft = accum * forwardMask * (0.65 + mie);
                half3 color = _SunTint.rgb * mainLight.color * (half)(shaft * intensity);
                return half4(color, 0.0h);
            }
            ENDHLSL
        }
    }
    Fallback Off
}

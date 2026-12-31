Shader "PostOffice/URP_CounterGlass"
{
    Properties
    {
        _BaseColor("Glass Tint (Alpha = Base Opacity)", Color) = (0.76, 0.89, 0.94, 0.14)
        _EdgeColor("Fresnel / Sheen Color", Color) = (0.90, 0.96, 1.0, 1.0)
        _FresnelPower("Fresnel Power", Range(0.5, 8.0)) = 3.2
        _FresnelStrength("Fresnel Opacity Boost", Range(0.0, 0.6)) = 0.28
        _ReflectionStrength("Environment Reflection Strength", Range(0.0, 0.5)) = 0.16
        _MaxHighlight("Max Reflection / Glare Clamp", Range(0.05, 0.5)) = 0.28
        _StreakStrength("Diagonal Glass Streak Strength", Range(0.0, 0.25)) = 0.08
        _StreakScale("Diagonal Streak Scale", Range(0.1, 3.0)) = 0.65
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "ForwardGlass"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 positionWS  : TEXCOORD0;
                float3 normalWS    : TEXCOORD1;
                float  fogFactor   : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half4 _EdgeColor;
                half  _FresnelPower;
                half  _FresnelStrength;
                half  _ReflectionStrength;
                half  _MaxHighlight;
                half  _StreakStrength;
                half  _StreakScale;
            CBUFFER_END

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                VertexPositionInputs posInputs = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs normInputs = GetVertexNormalInputs(input.normalOS);

                output.positionHCS = posInputs.positionCS;
                output.positionWS  = posInputs.positionWS;
                output.normalWS    = normInputs.normalWS;
                output.fogFactor   = ComputeFogFactor(posInputs.positionCS.z);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float3 N = normalize(input.normalWS);
                float3 V = normalize(GetWorldSpaceViewDir(input.positionWS));

                // Double-sided Fresnel so both customer and operator sides behave identically
                half ndv = saturate(abs(dot(N, V)));
                half fresnel = pow(1.0h - ndv, _FresnelPower);

                // Subtle environment reflection, strictly clamped so ceiling lights never blow out
                float3 R = reflect(-V, dot(N, V) >= 0.0 ? N : -N);
                half3 envRefl = GlossyEnvironmentReflection(R, 0.12h, 1.0h);
                half reflLuma = dot(envRefl, half3(0.299h, 0.587h, 0.114h));
                if (reflLuma > _MaxHighlight)
                {
                    envRefl *= (_MaxHighlight / max(reflLuma, 1e-4h));
                }

                // Soft diagonal glass sheen streaks in world-space (view-independent, subtle)
                float diag = (input.positionWS.x + input.positionWS.z) * _StreakScale + input.positionWS.y * 1.15;
                float s1 = smoothstep(0.45, 0.65, abs(frac(diag * 0.35) - 0.5) * 2.0);
                float s2 = smoothstep(0.80, 0.94, abs(frac(diag * 0.35 + 0.18) - 0.5) * 2.0);
                half streak = (half)(s1 * 0.35 + s2 * 0.65) * _StreakStrength;

                half3 color = _BaseColor.rgb;
                color = lerp(color, _EdgeColor.rgb, saturate(fresnel * 0.75h));
                color += envRefl * _ReflectionStrength;
                color += _EdgeColor.rgb * streak;

                half alpha = saturate(_BaseColor.a + fresnel * _FresnelStrength + streak * 0.8h);
                color = MixFog(color, input.fogFactor);

                return half4(color, alpha);
            }
            ENDHLSL
        }
    }

    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}

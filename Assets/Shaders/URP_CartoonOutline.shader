Shader "PostOffice/URP_CartoonOutline"
{
    Properties
    {
        [Header(Master)]
        _EffectIntensity ("Effect Intensity", Range(0, 1)) = 1.0

        [Header(Outline)]
        _OutlineColor ("Outline Color", Color) = (0.08, 0.08, 0.10, 1.0)
        _OutlineThickness ("Outline Thickness (px)", Range(0.5, 4.0)) = 1.75
        _DepthThreshold ("Depth Threshold", Range(0.05, 5.0)) = 0.65
        _DepthNormalThreshold ("Grazing Angle Threshold", Range(0.0, 1.0)) = 0.5
        _DepthNormalThresholdScale ("Grazing Angle Scale", Range(1.0, 12.0)) = 7.0
        _NormalThreshold ("Normal Threshold", Range(0.1, 2.0)) = 1.15
        _NormalEdgeStrength ("Interior Crease Strength", Range(0, 1)) = 0.40
        _FadeStart ("Distance Fade Start (m)", Range(2.0, 40.0)) = 12.0
        _FadeEnd ("Distance Fade End (m)", Range(5.0, 80.0)) = 28.0

        [Header(Light Cel Shading)]
        _CelStrength ("Cel Shading Strength", Range(0, 1)) = 0.35
        _CelSteps ("Cel Shading Bands", Range(2, 10)) = 5.0
        _SaturationBoost ("Saturation Boost", Range(0.5, 1.5)) = 1.08
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
        }

        ZWrite Off
        Cull Off
        ZTest Always

        Pass
        {
            Name "CartoonOutlinePass"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareNormalsTexture.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _EffectIntensity;
                float4 _OutlineColor;
                float _OutlineThickness;
                float _DepthThreshold;
                float _DepthNormalThreshold;
                float _DepthNormalThresholdScale;
                float _NormalThreshold;
                float _NormalEdgeStrength;
                float _FadeStart;
                float _FadeEnd;
                float _CelStrength;
                float _CelSteps;
                float _SaturationBoost;
            CBUFFER_END

            // Sample linear eye depth safely in both Desktop and Stereo VR
            float SampleLinearDepth(float2 uv, out float rawDepth)
            {
                rawDepth = SampleSceneDepth(uv);
                return LinearEyeDepth(rawDepth, _ZBufferParams);
            }

            // Reconstruct view-space direction from screen UV for grazing-angle compensation
            float3 GetViewDirectionWS(float2 uv, float rawDepth)
            {
                float3 worldPos = ComputeWorldSpacePosition(uv, rawDepth, UNITY_MATRIX_I_VP);
                return normalize(_WorldSpaceCameraPos - worldPos);
            }

            float3 ApplyLightCelShading(float3 color)
            {
                float luma = dot(color, float3(0.2126, 0.7152, 0.0722));
                if (luma <= 0.0001)
                    return color;

                // Softly step luminance in perceptual (gamma-like) space so darks and midtones stay clean
                float perceptual = pow(saturate(luma), 0.45);
                float stepped = floor(perceptual * _CelSteps + 0.5) / _CelSteps;
                // Smooth slightly around band transitions to avoid harsh banding flicker in VR
                float softStepped = lerp(perceptual, stepped, 0.75);
                float targetLuma = pow(max(softStepped, 0.0), 1.0 / 0.45);

                float scale = targetLuma / max(luma, 0.0001);
                float3 celColor = color * clamp(scale, 0.5, 1.5);
                float3 blended = lerp(color, celColor, _CelStrength);

                // Subtle saturation lift for cartoon vibrancy
                float finalLuma = dot(blended, float3(0.2126, 0.7152, 0.0722));
                return lerp(finalLuma.xxx, blended, _SaturationBoost);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float2 uv = input.texcoord;
                float4 sceneColor = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv);

                if (_EffectIntensity <= 0.001)
                    return sceneColor;

                float rawDepthCenter;
                float depthCenter = SampleLinearDepth(uv, rawDepthCenter);

                // Skip skybox / far plane pixels
                #if UNITY_REVERSED_Z
                    bool isSky = rawDepthCenter <= 0.00001;
                #else
                    bool isSky = rawDepthCenter >= 0.99999;
                #endif

                float3 stylizedColor = isSky ? sceneColor.rgb : ApplyLightCelShading(sceneColor.rgb);

                // Lightweight 4-tap cardinal cross with continuous sub-pixel offset for connected, smooth outlines
                float2 offset = _BlitTexture_TexelSize.xy * (_OutlineThickness * 0.5);

                float2 uvL = uv - float2(offset.x, 0.0);
                float2 uvR = uv + float2(offset.x, 0.0);
                float2 uvD = uv - float2(0.0, offset.y);
                float2 uvU = uv + float2(0.0, offset.y);

                float rawL, rawR, rawD, rawU;
                float dL = SampleLinearDepth(uvL, rawL);
                float dR = SampleLinearDepth(uvR, rawR);
                float dD = SampleLinearDepth(uvD, rawD);
                float dU = SampleLinearDepth(uvU, rawU);

                float3 nL = SampleSceneNormals(uvL);
                float3 nR = SampleSceneNormals(uvR);
                float3 nD = SampleSceneNormals(uvD);
                float3 nU = SampleSceneNormals(uvU);
                float3 nCenter = SampleSceneNormals(uv);

                // Grazing-angle compensation so floors/walls viewed at shallow angles don't trigger depth outlines
                float3 viewDirWS = isSky ? float3(0, 0, 1) : GetViewDirectionWS(uv, rawDepthCenter);
                float NdotV = 1.0 - saturate(dot(nCenter, viewDirWS));
                float normalThreshold01 = saturate((NdotV - _DepthNormalThreshold) / max(1.0 - _DepthNormalThreshold, 0.001));
                float grazingMultiplier = normalThreshold01 * _DepthNormalThresholdScale + 1.0;

                // Relative depth difference with smooth anti-aliased transition
                float depthDiffX = dR - dL;
                float depthDiffY = dU - dD;
                float edgeDepth = sqrt(depthDiffX * depthDiffX + depthDiffY * depthDiffY);
                float scaledDepthThreshold = _DepthThreshold * grazingMultiplier * max(depthCenter * 0.12, 0.08);
                float depthEdge = smoothstep(scaledDepthThreshold * 0.65, scaledDepthThreshold * 1.25, edgeDepth);

                // Normal difference for crisp low-poly interior creases with smooth transition
                float3 normalDiffX = nR - nL;
                float3 normalDiffY = nU - nD;
                float edgeNormal = sqrt(dot(normalDiffX, normalDiffX) + dot(normalDiffY, normalDiffY));
                float normalEdge = smoothstep(_NormalThreshold * 0.65, _NormalThreshold * 1.25, edgeNormal) * _NormalEdgeStrength;

                float edge = max(depthEdge, normalEdge);

                // Distance fade to prevent far-away aliasing / VR shimmer
                float distFade = 1.0 - smoothstep(_FadeStart, _FadeEnd, depthCenter);
                edge *= distFade;

                // Do not draw normal-based outlines on pure skybox
                if (isSky)
                    edge = depthEdge * 0.5;

                float outlineAlpha = saturate(edge * _OutlineColor.a);
                float3 finalRgb = lerp(stylizedColor, _OutlineColor.rgb, outlineAlpha);
                finalRgb = lerp(sceneColor.rgb, finalRgb, _EffectIntensity);

                return half4(finalRgb, sceneColor.a);
            }
            ENDHLSL
        }
    }
}

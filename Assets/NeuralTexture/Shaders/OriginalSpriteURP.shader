// 比較用: 元画像 (通常のアルファ、sRGB テクスチャ) を描画する。
// 頂点処理、タグ、ブレンド設定は NeuralSpriteURP.shader と同じにして、
// 2 つのモードの差がフラグメントシェーダーの処理だけになるようにしている。
Shader "NeuralTexture/OriginalSpriteURP"
{
    Properties
    {
        [MainTexture] _MainTex ("Original Texture", 2D) = "white" {}
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
            "PreviewType" = "Plane"
        }

        // Premultiplied Alpha (NeuralSpriteURP と同じ)
        Blend One OneMinusSrcAlpha
        ZWrite Off
        Cull Off

        Pass
        {
            Name "OriginalSprite"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                // sRGB テクスチャなので、サンプリング結果は Linear になっている。
                half4 color = SAMPLE_TEXTURE2D(_MainTex, sampler_LinearClamp, input.uv);
                // 元画像は通常のアルファなので、Premultiplied に変換して返す。
                color.rgb *= color.a;
                return color;
            }
            ENDHLSL
        }
    }
}

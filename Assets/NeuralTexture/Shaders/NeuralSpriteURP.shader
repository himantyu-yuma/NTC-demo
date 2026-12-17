// 画像ごとの Latent テクスチャ 2 枚を、全画像で共有する MLP でデコードして描画する。
// MLP の重みは trainer/train.py が NeuralTextureWeights.hlsl に書き出す。
// 出力は Linear 色空間の Premultiplied Alpha なので、色変換をせずにそのまま返す。
Shader "NeuralTexture/NeuralSpriteURP"
{
    Properties
    {
        _LatentHi ("Latent Hi (1/4)", 2D) = "gray" {}
        _LatentLo ("Latent Lo (1/8)", 2D) = "gray" {}
        // SpriteRenderer がスプライトのテクスチャを設定するための受け口。描画には使わない。
        [HideInInspector] [PerRendererData] _MainTex ("Sprite Texture (unused)", 2D) = "white" {}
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

        // Premultiplied Alpha
        Blend One OneMinusSrcAlpha
        ZWrite Off
        Cull Off

        Pass
        {
            // LightMode を付けない Pass は SRPDefaultUnlit として扱われ、Universal Renderer で描画される。
            Name "NeuralSprite"

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "NeuralTextureWeights.hlsl"

            TEXTURE2D(_LatentHi);
            TEXTURE2D(_LatentLo);
            // サンプラーは URP の Core.hlsl が宣言する sampler_LinearClamp を使う。
            // インポート設定に関係なく、学習時 (bilinear / border) と同じ Bilinear + Clamp になる。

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
                half4 hi = SAMPLE_TEXTURE2D(_LatentHi, sampler_LinearClamp, input.uv);
                half4 lo = SAMPLE_TEXTURE2D(_LatentLo, sampler_LinearClamp, input.uv);

                half x[NT_INPUT_DIM] = { hi.r, hi.g, hi.b, hi.a, lo.r, lo.g, lo.b, lo.a };

                // Layer 1: 8 -> HIDDEN_DIM, ReLU
                half h1[NT_HIDDEN_DIM];
                [unroll]
                for (int i = 0; i < NT_HIDDEN_DIM; i++)
                {
                    half sum = NT_B1[i];
                    [unroll]
                    for (int j = 0; j < NT_INPUT_DIM; j++)
                    {
                        sum += NT_W1[i * NT_INPUT_DIM + j] * x[j];
                    }
                    h1[i] = max(sum, 0.0h);
                }

                // Layer 2: HIDDEN_DIM -> HIDDEN_DIM, ReLU
                half h2[NT_HIDDEN_DIM];
                [unroll]
                for (int i2 = 0; i2 < NT_HIDDEN_DIM; i2++)
                {
                    half sum = NT_B2[i2];
                    [unroll]
                    for (int j2 = 0; j2 < NT_HIDDEN_DIM; j2++)
                    {
                        sum += NT_W2[i2 * NT_HIDDEN_DIM + j2] * h1[j2];
                    }
                    h2[i2] = max(sum, 0.0h);
                }

                // Output Layer: HIDDEN_DIM -> 4, Sigmoid
                half4 result;
                [unroll]
                for (int i3 = 0; i3 < NT_OUTPUT_DIM; i3++)
                {
                    half sum = NT_B3[i3];
                    [unroll]
                    for (int j3 = 0; j3 < NT_HIDDEN_DIM; j3++)
                    {
                        sum += NT_W3[i3 * NT_HIDDEN_DIM + j3] * h2[j3];
                    }
                    // half では exp(-sum) が sum < -11 付近で inf になるので、先に範囲を制限する。
                    sum = clamp(sum, -10.0h, 10.0h);
                    result[i3] = 1.0h / (1.0h + exp(-sum));
                }

                return result;
            }
            ENDHLSL
        }
    }
}

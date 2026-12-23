using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using SkiaSharp;

namespace DownloadHDAvalonia.Services
{
    public class TreatmentAdjusts
    {
        public float linearSaturation { get; set; } = 1.0f;
        public float linearRed { get; set; } = 1.0f;
        public float linearBlue { get; set; } = 1.0f;
        public float exposure { get; set; } = 1.0f;
        public float contrast { get; set; } = 1.0f;
        public float brightness { get; set; } = 0.0f;
        public float sharpness { get; set; } = 0.0f;

        public bool HasAdjustments()
        {
            return linearSaturation != 1.0f ||
                    linearRed != 1.0f ||
                    linearBlue != 1.0f ||
                    exposure != 1.0f ||
                    contrast != 1.0f ||
                    brightness != 0.0f ||
                    sharpness != 0.0f;
        }
    }

    public static class ColorCorrection
    {
        public class ImageProcessor
        {
            private const float GAMMA = 2.2f;

            /// <summary>
            /// O perfil de cor da foto, para ir junto com os pixels, que são gravados com os valores do arquivo, sem conversão.
            /// Null no sRGB, que é o presumido. Vem do SKCodec porque o SKBitmap.Decode do SkiaSharp 2.88 o descarta.
            /// </summary>
            internal static SKColorSpace? PerfilParaGravar(byte[] foto)
            {
                using var codec = SKCodec.Create(new MemoryStream(foto));
                var perfil = codec?.Info.ColorSpace;
                return perfil is { IsSrgb: false } ? perfil : null;
            }

            public static byte[] ProcessImage(byte[] source, TreatmentAdjusts adjusts, SKEncodedImageFormat format = SKEncodedImageFormat.Jpeg)
            {
                if (source == null || source.Length == 0)
                    return source;

                if (!adjusts.HasAdjustments())
                    return source;

                using var input = new MemoryStream(source);
                using var decodificada = SKBitmap.Decode(input);

                if (decodificada == null)
                    return source;

                // foto em tons de cinza vem com 1 byte por ponto; a conta abaixo espera 4
                using var skBitmap = decodificada.ColorType == SKColorType.Bgra8888 ? decodificada : decodificada.Copy(SKColorType.Bgra8888);

                if (skBitmap == null)
                    return source;

                int width = skBitmap.Width;
                int height = skBitmap.Height;
                int stride = width * 4;
                byte[] pixels = new byte[height * stride];

                // Copia os pixels da imagem para um array
                Marshal.Copy(skBitmap.GetPixels(), pixels, 0, pixels.Length);

                // Processamento
                ProcessPixels(pixels, width, height, adjusts);

                // Cria novo bitmap com os pixels processados
                using var perfil = PerfilParaGravar(source);
                var outputBitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul, perfil));
                Marshal.Copy(pixels, 0, outputBitmap.GetPixels(), pixels.Length);

                // Exporta como JPEG, ou no formato pedido
                using var outputStream = new MemoryStream();
                using (var image = SKImage.FromBitmap(outputBitmap))
                using (var data = image.Encode(format, 100))
                {
                    data.SaveTo(outputStream);
                }

                return outputStream.ToArray();
            }

            // A mesma conta do Exportador e do servidor que calcula os ajustes (ColorCorrection/lesser_treatment.py). O teste
            // A_formula_2_0_da_os_mesmos_pixels_do_Exportador confere os dois apps contra o mesmo gabarito.
            private static void ProcessPixels(byte[] pixels, int width, int height, TreatmentAdjusts adjusts)
            {
                // Primeira passada: aplicar correções no espaço linear
                Parallel.For(0, height, y =>
                {
                    for (int x = 0; x < width; x++)
                    {
                        int index = (y * width + x) * 4;

                        // Get RGB values (BGR order in memory)
                        float b = pixels[index] / 255.0f;
                        float g = pixels[index + 1] / 255.0f;
                        float r = pixels[index + 2] / 255.0f;
                        byte a = pixels[index + 3];

                        // Convert to linear space (gamma correction)
                        r = (float)Math.Pow(r, GAMMA);
                        g = (float)Math.Pow(g, GAMMA);
                        b = (float)Math.Pow(b, GAMMA);

                        // Calculate mean and protection mask (consistente com Python)
                        float mean = (r + g + b) / 3.0f;
                        float threshold_start = 220.0f / 255.0f; // 0.86 como no Python
                        float threshold_max = 1.0f;
                        float protection = 1.0f - Math.Min(Math.Max((mean - threshold_start) / (threshold_max - threshold_start), 0.0f), 1.0f);

                        // Apply chromatic correction with protection (consistente com Python)
                        float saturationEffectR = (r - mean) * adjusts.linearSaturation;
                        float saturationEffectG = (g - mean) * adjusts.linearSaturation;
                        float saturationEffectB = (b - mean) * adjusts.linearSaturation;

                        r = mean + (saturationEffectR * protection);
                        g = mean + (saturationEffectG * protection);
                        b = mean + (saturationEffectB * protection);

                        // Apply white balance (consistente com Python)
                        r *= adjusts.linearRed;
                        b *= adjusts.linearBlue;

                        // Clip values (consistente com Python)
                        r = Math.Min(Math.Max(r, 0.0f), 1.0f);
                        g = Math.Min(Math.Max(g, 0.0f), 1.0f);
                        b = Math.Min(Math.Max(b, 0.0f), 1.0f);

                        // Convert back from linear space (reverse gamma)
                        r = (float)Math.Pow(r, 1.0f / GAMMA);
                        g = (float)Math.Pow(g, 1.0f / GAMMA);
                        b = (float)Math.Pow(b, 1.0f / GAMMA);

                        // Convert to uint8 range (0-255)
                        r = Math.Min(Math.Max(r, 0.0f), 1.0f) * 255.0f;
                        g = Math.Min(Math.Max(g, 0.0f), 1.0f) * 255.0f;
                        b = Math.Min(Math.Max(b, 0.0f), 1.0f) * 255.0f;

                        // Apply exposure (consistente com Python)
                        r *= adjusts.exposure;
                        g *= adjusts.exposure;
                        b *= adjusts.exposure;

                        // Apply contrast (consistente com Python - convertScaleAbs com alpha=contrast, beta=0)
                        r = r * adjusts.contrast;
                        g = g * adjusts.contrast;
                        b = b * adjusts.contrast;

                        // Apply brightness (consistente com Python - convertScaleAbs com alpha=1.0, beta=brightness)
                        r += adjusts.brightness;
                        g += adjusts.brightness;
                        b += adjusts.brightness;

                        // Convert back to bytes with proper clamping
                        pixels[index] = (byte)(Math.Min(Math.Max(b, 0.0f), 255.0f));
                        pixels[index + 1] = (byte)(Math.Min(Math.Max(g, 0.0f), 255.0f));
                        pixels[index + 2] = (byte)(Math.Min(Math.Max(r, 0.0f), 255.0f));
                        pixels[index + 3] = a;
                    }
                });

                // Segunda passada: aplicar sharpness (se necessário)
                if (adjusts.sharpness != 0.0f)
                {
                    ApplySharpness(pixels, width, height, adjusts.sharpness);
                }
            }

            private static void ApplySharpness(byte[] pixels, int width, int height, float intensity)
            {
                // Kernel de sharpness (consistente com Python)
                int[,] kernel = new int[,] {
                    { 0, -1,  0 },
                    {-1,  5, -1},
                    { 0, -1,  0 }
                };

                byte[] originalPixels = new byte[pixels.Length];
                Array.Copy(pixels, originalPixels, pixels.Length);

                float alpha = intensity / 100.0f; // Convertendo percentual para decimal

                Parallel.For(1, height - 1, y =>
                {
                    for (int x = 1; x < width - 1; x++)
                    {
                        int index = (y * width + x) * 4;

                        for (int c = 0; c < 3; c++) // RGB channels
                        {
                            float sharpened = 0;
                            
                            // Aplicar kernel
                            for (int ky = -1; ky <= 1; ky++)
                            {
                                for (int kx = -1; kx <= 1; kx++)
                                {
                                    int pixelIndex = ((y + ky) * width + (x + kx)) * 4;
                                    sharpened += originalPixels[pixelIndex + c] * kernel[ky + 1, kx + 1];
                                }
                            }

                            // Aplicar weighted blend (consistente com Python)
                            float original = originalPixels[index + c];
                            float result = original * (1.0f - alpha) + sharpened * alpha;
                            
                            pixels[index + c] = (byte)Math.Min(Math.Max(result, 0.0f), 255.0f);
                        }
                    }
                });
            }
        }
    }
}





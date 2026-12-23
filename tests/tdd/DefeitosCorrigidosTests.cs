using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DownloadHDAvalonia.Services;
using Newtonsoft.Json;
using SharedClientSide.Testes;
using SkiaSharp;
using Xunit;

namespace DownloadHDAvalonia.Tests;

/// <summary>Defeitos antigos do Download HD, sem relação com a receita de cor. Cada teste falhou antes da correção.</summary>
public class DefeitosCorrigidosTests
{
    private static readonly TreatmentAdjusts Ajuste = new() { linearSaturation = 1.1f, contrast = 1.05f, brightness = 1.1f, sharpness = 1.1f };

    /// <summary>A fórmula antiga lia 4 bytes por ponto numa foto que só tem 1, e derrubava o app inteiro.</summary>
    [Fact]
    public void Foto_em_tons_de_cinza_nao_derruba_o_app()
    {
        byte[] cinza = Fotos.JpegCinza();
        var (largura, altura, pixels) = Fotos.Decodificar(ColorCorrection.ImageProcessor.ProcessImage(cinza, Ajuste));
        Assert.Equal((180, 120), (largura, altura));
        for (int i = 0; i < 90 * 4; i += 4) Assert.InRange(pixels[i + 1], pixels[i] - 1, pixels[i] + 1); // continua cinza
    }

    public static TheoryData<string, string> Gabarito => new()
    {
        // os valores de brilho e nitidez que o modelo usa por padrão, e um caso forte
        { "formula_2_0_tipica.png", "{\"linearSaturation\":1.1,\"linearRed\":1.03,\"linearBlue\":0.97,\"exposure\":1.05,\"contrast\":1.05,\"brightness\":1.1,\"sharpness\":1.1}" },
        { "formula_2_0_forte.png", "{\"linearSaturation\":1.3,\"linearRed\":1.1,\"linearBlue\":0.9,\"exposure\":1.1,\"contrast\":1.1,\"brightness\":1.6,\"sharpness\":1.2}" },
        // campo que não veio não ajusta nada
        { "formula_2_0_so_exposicao.png", "{\"exposure\":1.1}" },
    };

    /// <summary>
    /// A fórmula do Download HD clareava a foto: a do Exportador é a mesma conta do servidor que calcula os ajustes, e a
    /// que o formando vê na web fica perto dela.
    /// </summary>
    [Theory]
    [MemberData(nameof(Gabarito))]
    public void A_formula_2_0_da_os_mesmos_pixels_do_Exportador(string gabarito, string ajuste)
    {
        byte[] entrada = File.ReadAllBytes(Dados("formula_2_0_entrada.jpg"));
        var valores = JsonConvert.DeserializeObject<TreatmentAdjusts>(ajuste)!;
        var (largura, altura, esperados) = Fotos.Decodificar(File.ReadAllBytes(Dados(gabarito)));
        Assert.Equal(Fotos.JpegComoOAppGrava(largura, altura, esperados), ColorCorrection.ImageProcessor.ProcessImage(entrada, valores));
    }

    [Fact]
    public async Task Em_PNG_a_foto_2_0_tambem_recebe_a_cor()
    {
        using var lote = new Lote(true, "2.0");
        Assert.True((await lote.Baixar(prefereTratada: true, comprimir: false)).success);
        byte[] png = lote.Gravada(Path.ChangeExtension(Lote.Evento, ".png"));
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png.Take(4));
        // a mesma cor do JPEG, sem a perda dele
        var (_, _, comPerda) = Fotos.Decodificar(lote.ComFormulaAntiga());
        var (w, h, semPerda) = Fotos.Decodificar(png);
        Assert.Equal(Fotos.JpegComoOAppGrava(w, h, semPerda), lote.ComFormulaAntiga());
        Assert.NotEqual(comPerda, semPerda);
        Assert.Equal(Fotos.PngComoOAppGrava(lote.Tratada), lote.Gravada(Path.ChangeExtension(Lote.Reconhecimento, ".png"))); // sem ajuste
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Foto_que_ja_esta_na_pasta_nao_e_baixada_de_novo(bool comprimir)
    {
        using var lote = new Lote(true, "2.0");
        await lote.Baixar(true, comprimir);
        int antes = lote.Servidor.PedidosDe("GetPhotoSasLink").Length;
        Assert.Equal(2, antes);
        await lote.Baixar(true, comprimir);
        Assert.Equal(antes, lote.Servidor.PedidosDe("GetPhotoSasLink").Length);
    }

    /// <summary>A conferência final acusa a foto com menos de 10 KB, mas a nova tentativa a pulava porque o arquivo existe.</summary>
    [Fact]
    public async Task Foto_que_a_conferencia_acusa_e_baixada_de_novo()
    {
        using var lote = new Lote(null, null);
        await lote.Baixar(false);
        lote.Estragar(Lote.Evento);
        Assert.True((await lote.Baixar(false)).success);
        Assert.Equal(lote.Original, lote.Gravada(Lote.Evento));
    }

    [Fact]
    public void A_formula_antiga_mantem_o_perfil_de_cor_que_nao_e_sRGB()
    {
        byte[] adobe = Fotos.JpegAdobeRgb();
        using var original = SKCodec.Create(new MemoryStream(adobe));
        Assert.False(original.Info.ColorSpace.IsSrgb);
        using var codec = SKCodec.Create(new MemoryStream(ColorCorrection.ImageProcessor.ProcessImage(adobe, Ajuste)));
        Assert.False(codec.Info.ColorSpace.IsSrgb);
        // e a foto sRGB continua sem perfil nenhum, como sempre
        Assert.True(ColorCorrection.ImageProcessor.ProcessImage(Fotos.Jpeg(1), Ajuste).AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes("ICC_PROFILE")) < 0);
    }

    [Fact]
    public async Task O_PNG_sem_correcao_tambem_mantem_o_perfil()
    {
        using var lote = new Lote(true, "3.0", Fotos.JpegAdobeRgb());
        await lote.Baixar(prefereTratada: true, comprimir: false);
        using var codec = SKCodec.Create(new MemoryStream(lote.Gravada(Path.ChangeExtension(Lote.Evento, ".png"))));
        Assert.False(codec.Info.ColorSpace.IsSrgb);
    }

    private static string Dados(string nome) => Path.Combine(AppContext.BaseDirectory, "dados", nome);
}

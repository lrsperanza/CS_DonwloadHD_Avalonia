using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using DownloadHDAvalonia.Models.Company;
using DownloadHDAvalonia.Services;
using LetsPic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SharedClientSide.Cor;
using SkiaSharp;
using SharedClientSide.Testes;
using Xunit;

namespace DownloadHDAvalonia.Tests;

/// <summary>O lote inteiro com a chave ligada: cliente, fonte, adaptador e biblioteca de verdade; só o servidor é de mentira.</summary>
public class ComReceitaTests
{
    private static readonly byte[] Receita = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "dados", "sint_a.colormap"));

    private readonly ConcurrentQueue<string> _log = new();

    private Lote Ligar(Lote lote, IFonteDeColormap? fonte = null, AplicarReceita? aplicar = null)
    {
        lote.Servico.ReceitaDeCor = new ReceitaDeCor(fonte ?? new FonteDeColormapDoServidor(new ServidorDeColormap()), _log.Enqueue, aplicar);
        return lote;
    }

    /// <summary>A foto do evento tem receita; a de reconhecimento, não.</summary>
    private static void SoOEventoTemReceita(Lote lote) => lote.Servidor.TemReceita(Receita, Lote.Evento);

    private static async Task<FotoCorrigida> PeloAdaptador(byte[] foto)
    {
        var resultado = await CorDaFoto.AplicarAsync(foto, Receita, Modo.Completo, 1f, default);
        return resultado!.Foto ?? throw new InvalidOperationException(resultado.Motivo!.ToString());
    }

    [Fact]
    public async Task Com_receita_grava_os_pixels_do_adaptador_sobre_a_mesma_imagem_de_hoje()
    {
        using var lote = Ligar(new Lote(true, "3.0"));
        SoOEventoTemReceita(lote);

        Assert.True((await lote.Baixar(prefereTratada: true)).success);

        FotoCorrigida esperada = await PeloAdaptador(lote.Tratada);
        Assert.Equal(Fotos.JpegComoOAppGrava(esperada.Largura, esperada.Altura, esperada.Bgra), lote.Gravada(Lote.Evento));
        Assert.NotEqual(lote.ComFormulaAntiga(), lote.Gravada(Lote.Evento));
        Assert.Equal(lote.Tratada, lote.Gravada(Lote.Reconhecimento)); // sem receita: como hoje
        Assert.Equal(2, lote.Arquivos().Length); // nenhum temporário sobrou
        Assert.Empty(_log);
        // um pedido só, com as fotos do lote
        Assert.Single(lote.Servidor.PedidosDe("GetColorMapLinks"));
        Assert.Empty(lote.Servidor.PedidosDe("foto-original"));
    }

    /// <summary>Só o autotratamento 3.0 gera receita (decisão do dono, 22/12/2026): as outras turmas saem como antes dela existir.</summary>
    [Theory]
    [InlineData("2.0")] // segue com a fórmula antiga
    [InlineData("1.0")]
    [InlineData(null)]
    public async Task Fora_do_tratamento_3_0_o_servidor_nem_e_consultado(string? versao)
    {
        using var lote = Ligar(new Lote(true, versao));
        SoOEventoTemReceita(lote);
        await lote.Baixar(prefereTratada: true);
        Assert.Equal(versao == "2.0" ? lote.ComFormulaAntiga() : lote.Tratada, lote.Gravada(Lote.Evento));
        Assert.Equal(lote.Tratada, lote.Gravada(Lote.Reconhecimento));
        Assert.Empty(lote.Servidor.PedidosDe("GetColorMapLinks"));
        Assert.Empty(_log);
    }

    [Fact]
    public async Task Sem_receita_a_foto_2_0_recebe_a_formula_antiga_como_hoje()
    {
        using var lote = Ligar(new Lote(true, "2.0"), new FonteDeColormapVazia());
        await lote.Baixar(prefereTratada: true);
        Assert.Equal(lote.ComFormulaAntiga(), lote.Gravada(Lote.Evento));
        Assert.Equal(lote.Tratada, lote.Gravada(Lote.Reconhecimento));
    }

    [Fact]
    public async Task Chave_desligada_nao_pergunta_nada_ao_servidor()
    {
        using var lote = new Lote(true, "3.0");
        SoOEventoTemReceita(lote);
        await lote.Baixar(prefereTratada: true);
        Assert.Equal(lote.Tratada, lote.Gravada(Lote.Evento));
        Assert.Empty(lote.Servidor.PedidosDe("GetColorMapLinks"));
    }

    [Theory]
    [InlineData(true, false)] // o usuário desmarcou o tratamento
    [InlineData(false, true)] // turma sem tratamento
    public async Task Quem_nao_quer_a_foto_tratada_recebe_a_original_sem_receita(bool tratamento, bool prefere)
    {
        using var lote = Ligar(new Lote(tratamento, "3.0"));
        SoOEventoTemReceita(lote);
        await lote.Baixar(prefere);
        Assert.Equal(lote.Original, lote.Gravada(Lote.Evento));
        Assert.Empty(lote.Servidor.PedidosDe("GetColorMapLinks"));
    }

    [Theory]
    [InlineData(6, SKEncodedOrigin.RightTop)]
    [InlineData(8, SKEncodedOrigin.LeftBottom)]
    public async Task Foto_em_pe_sai_em_pe_e_nao_girada_duas_vezes(int exif, SKEncodedOrigin naEntrada)
    {
        byte[] deLado = Fotos.ComOrientacao(Fotos.Jpeg(3, 180, 120), exif);
        Assert.Equal(naEntrada, Fotos.Orientacao(deLado));
        using var lote = Ligar(new Lote(true, "3.0", deLado));
        SoOEventoTemReceita(lote);

        await lote.Baixar(prefereTratada: true);

        byte[] gravada = lote.Gravada(Lote.Evento);
        var (largura, altura, _) = Fotos.Decodificar(gravada);
        Assert.Equal((120, 180), (largura, altura));                     // os pixels já estão em pé
        Assert.Equal(SKEncodedOrigin.TopLeft, Fotos.Orientacao(gravada)); // e a etiqueta não manda girar de novo
        FotoCorrigida esperada = await PeloAdaptador(deLado);
        Assert.Equal(Fotos.JpegComoOAppGrava(120, 180, esperada.Bgra), gravada);
    }

    [Fact]
    public async Task Em_PNG_os_pixels_gravados_sao_exatamente_os_do_adaptador()
    {
        using var lote = Ligar(new Lote(true, "3.0"));
        SoOEventoTemReceita(lote);
        await lote.Baixar(prefereTratada: true, comprimir: false);
        Assert.Equal((await PeloAdaptador(lote.Tratada)).Bgra, Fotos.Decodificar(lote.Gravada(Path.ChangeExtension(Lote.Evento, ".png"))).bgra);
        Assert.Equal(Fotos.PngComoOAppGrava(lote.Tratada), lote.Gravada(Path.ChangeExtension(Lote.Reconhecimento, ".png")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Receita_corrompida_nao_derruba_o_lote_a_foto_sai_sem_cor_e_vai_para_o_log(bool comprimir)
    {
        using var lote = Ligar(new Lote(true, "3.0"));
        SoOEventoTemReceita(lote);
        lote.Servidor.Storage["a.colormap"] = _ => (200, Receita.Take(Receita.Length / 2).ToArray());

        Assert.True((await lote.Baixar(true, comprimir)).success);

        Assert.Equal(comprimir ? lote.Tratada : Fotos.PngComoOAppGrava(lote.Tratada),
            lote.Gravada(comprimir ? Lote.Evento : Path.ChangeExtension(Lote.Evento, ".png"))); // sem cor nenhuma
        string linha = Assert.Single(_log);
        Assert.Contains(Lote.Evento, linha);
        Assert.Contains(nameof(CodigoDaFalha.ReceitaInvalida), linha);
        Assert.Equal(2, lote.Arquivos().Length);
    }

    [Fact]
    public async Task Receita_que_nao_baixa_segue_a_mesma_regra()
    {
        using var lote = Ligar(new Lote(true, "3.0"));
        SoOEventoTemReceita(lote);
        lote.Servidor.Storage["a.colormap"] = _ => (403, Array.Empty<byte>());
        Assert.True((await lote.Baixar(prefereTratada: true)).success);
        Assert.Equal(lote.Tratada, lote.Gravada(Lote.Evento));
        Assert.Contains(Lote.Evento, Assert.Single(_log));
        Assert.DoesNotContain("segredo", string.Join("", _log));
        Assert.Equal(2, lote.Servidor.PedidosDe("a.colormap").Length); // tentou com um link novo, uma vez
    }

    [Theory]
    [InlineData(400, "grande demais")]
    [InlineData(404, "Collection not found")]
    [InlineData(503, "")]
    [InlineData(200, "isto não é a lista")]
    [InlineData(ServidorDeMentira.Queda, "")]
    public async Task Bloco_que_falha_sai_byte_a_byte_como_hoje_com_uma_linha_de_log(int status, string corpo)
    {
        using var lote = Ligar(new Lote(true, "3.0"));
        lote.Servidor.RespostaDosMapas = _ => (status, corpo);

        Assert.True((await lote.Baixar(prefereTratada: true)).success);

        Assert.Equal(lote.Tratada, lote.Gravada(Lote.Evento)); // não se sabe se tinha receita
        Assert.Equal(lote.Tratada, lote.Gravada(Lote.Reconhecimento));
        Assert.Contains("2 foto(s)", Assert.Single(_log));
    }

    [Fact]
    public async Task Bloco_que_falha_em_PNG_tambem_sai_como_hoje()
    {
        using var lote = Ligar(new Lote(true, "3.0"));
        lote.Servidor.RespostaDosMapas = _ => (400, "x");
        await lote.Baixar(prefereTratada: true, comprimir: false);
        Assert.Equal(Fotos.PngComoOAppGrava(lote.Tratada), lote.Gravada(Path.ChangeExtension(Lote.Evento, ".png")));
        Assert.Single(_log);
    }

    [Fact]
    public async Task Link_vencido_e_renovado_e_a_foto_sai_com_a_receita()
    {
        using var lote = Ligar(new Lote(true, "3.0"));
        SoOEventoTemReceita(lote);
        lote.Servidor.Storage["a.colormap"] = vez => vez == 1 ? (400, Array.Empty<byte>()) : (200, Receita);
        await lote.Baixar(prefereTratada: true);
        FotoCorrigida esperada = await PeloAdaptador(lote.Tratada);
        Assert.Equal(Fotos.JpegComoOAppGrava(esperada.Largura, esperada.Altura, esperada.Bgra), lote.Gravada(Lote.Evento));
        Assert.Empty(_log);
    }

    [Fact]
    public async Task Servidor_antigo_sem_a_rota_deixa_tudo_como_hoje_e_so_e_perguntado_uma_vez()
    {
        using var lote = Ligar(new Lote(true, "3.0"));
        await lote.Baixar(prefereTratada: true);
        Assert.Equal(lote.Tratada, lote.Gravada(Lote.Evento));
        Assert.Equal(lote.Tratada, lote.Gravada(Lote.Reconhecimento));
        Assert.Single(lote.Servidor.PedidosDe("GetColorMapLinks"));
        Assert.Empty(_log);
    }

    [Fact]
    public void A_chave_vem_ligada_e_o_arquivo_de_opcoes_pode_desligar()
    {
        Assert.True(new OptionsModel().ApplyColormapInDownloadHD);
        Assert.True(JsonConvert.DeserializeObject<OptionsModel>("{\"AppTheme\":\"DarkMode\"}")!.ApplyColormapInDownloadHD);
        Assert.False(JsonConvert.DeserializeObject<OptionsModel>("{\"ApplyColormapInDownloadHD\":false}")!.ApplyColormapInDownloadHD);
    }
}

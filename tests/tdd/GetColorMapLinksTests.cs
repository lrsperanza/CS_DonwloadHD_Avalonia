using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SharedClientSide.Cor;
using SharedClientSide.ServerInteraction;
using SharedClientSide.Testes;
using Xunit;

namespace DownloadHDAvalonia.Tests;

/// <summary>
/// O LesserFunctionClient de verdade contra o contrato de 22/12/2026, num servidor deste computador. Nada aqui foi
/// conferido com o servidor real.
/// </summary>
public sealed class GetColorMapLinksTests : IDisposable
{
    private const string Rota = "GetColorMapLinks";
    private static readonly string[] Caminhos = { "1.Eventos/Baile/ANT_4460.jpg", "2.Reconhecimentos/FULANO - C123.JPG" };

    private readonly ServidorDeMentira _servidor = new();
    private readonly IServidorDeColormap _colormap = new ServidorDeColormap();

    public void Dispose() => _servidor.Dispose();

    private Task<System.Collections.Generic.IReadOnlyDictionary<string, string?>> Pedir(CancellationToken ct = default) =>
        _colormap.PedirLinksAsync(ServidorDeMentira.Turma, Caminhos, ct);

    [Fact]
    public async Task O_pedido_e_a_resposta_sao_os_do_contrato()
    {
        _servidor.RespostaDosMapas = _ => (200, @"[
            { ""shortPath"": ""1.Eventos/Baile/ANT_4460.jpg"", ""colorMapVersion"": 1024, ""link"": ""https://storage.googleapis.com/x?a=1"", ""expiresAt"": ""2026-12-22T15:30:00+00:00"" },
            { ""shortPath"": ""2.Reconhecimentos/FULANO - C123.JPG"", ""colorMapVersion"": null, ""link"": null, ""expiresAt"": null }]");

        var links = await Pedir();

        Assert.Equal("https://storage.googleapis.com/x?a=1", links[Caminhos[0]]);
        Assert.Null(links[Caminhos[1]]);

        var pedido = Assert.Single(_servidor.PedidosDe(Rota));
        Assert.Equal("/updown/api/v2/GetColorMapLinks", pedido.Caminho);
        Assert.Equal("Bearer " + ServidorDeMentira.TokenDeTeste, pedido.Autorizacao);
        Assert.StartsWith("application/json", pedido.TipoDoConteudo);
        JObject corpo = JObject.Parse(pedido.Corpo);
        Assert.Equal(ServidorDeMentira.TokenDeTeste, (string?)corpo["Token"]); // igual ao do header, como o contrato exige
        Assert.True(JToken.DeepEquals(
            JObject.FromObject(new { classCode = ServidorDeMentira.Turma, shortPaths = Caminhos }), corpo["Content"]));
    }

    [Theory]
    [InlineData(400, "pedido vazio ou grande demais")]
    [InlineData(404, "Collection not found")]
    public async Task Pedido_recusado_e_falha_e_nao_se_repete(int status, string corpo)
    {
        _servidor.RespostaDosMapas = _ => (status, corpo);
        var erro = await Assert.ThrowsAsync<FalhaAoObterReceitaException>(() => Pedir());
        Assert.Contains(status.ToString(), erro.Message);
        Assert.Single(_servidor.PedidosDe(Rota));
    }

    [Fact]
    public async Task Servidor_sem_a_rota_e_reconhecido()
    {
        await Assert.ThrowsAsync<RotaDeColormapAusenteException>(() => Pedir());
        Assert.Single(_servidor.PedidosDe(Rota));
    }

    [Fact]
    public async Task Erro_passageiro_e_repetido()
    {
        int vez = 0;
        _servidor.RespostaDosMapas = _ => ++vez == 1 ? (503, "") : (200, "[]");
        Assert.Empty(await Pedir());
        Assert.Equal(2, vez);
    }

    [Theory]
    [InlineData("isto não é JSON")]
    [InlineData("{\"success\": true}")]
    [InlineData("null")]
    [InlineData("")]
    public async Task Resposta_que_nao_e_a_lista_do_contrato_e_falha(string corpo)
    {
        _servidor.RespostaDosMapas = _ => (200, corpo);
        await Assert.ThrowsAsync<FalhaAoObterReceitaException>(() => Pedir());
    }

    [Fact]
    public async Task Cancelar_interrompe_as_repeticoes()
    {
        using var cts = new CancellationTokenSource();
        _servidor.RespostaDosMapas = _ => { cts.Cancel(); return (503, ""); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Pedir(cts.Token));
        Assert.Single(_servidor.PedidosDe(Rota));
    }

    [Fact]
    public async Task Servidor_que_nao_responde_e_falha_depois_do_tempo_limite()
    {
        TimeSpan padrao = LesserFunctionClient.ColorMapLinksTimeout;
        LesserFunctionClient.ColorMapLinksTimeout = TimeSpan.FromMilliseconds(300);
        try
        {
            _servidor.RespostaDosMapas = _ => { Task.Delay(3000).Wait(); return (200, "[]"); };
            var relogio = System.Diagnostics.Stopwatch.StartNew();
            await Assert.ThrowsAsync<FalhaAoObterReceitaException>(() => Pedir());
            Assert.True(relogio.ElapsedMilliseconds < 2500);
        }
        finally { LesserFunctionClient.ColorMapLinksTimeout = padrao; }
    }

    [Fact]
    public async Task O_download_vai_sem_login_e_devolve_os_bytes()
    {
        _servidor.Storage["a.colormap"] = _ => (200, new byte[] { 1, 2, 3 });
        Assert.Equal(new byte[] { 1, 2, 3 }, await _colormap.BaixarAsync(_servidor.LinkDoStorage("a.colormap"), default));
        Assert.Null(Assert.Single(_servidor.PedidosDe("storage")).Autorizacao);
    }

    [Fact]
    public async Task Link_recusado_pelo_storage_pede_outro_link()
    {
        _servidor.Storage["a.colormap"] = _ => (400, Array.Empty<byte>()); // o GCS responde 400 (ExpiredToken)
        Assert.Null(await _colormap.BaixarAsync(_servidor.LinkDoStorage("a.colormap"), default));
    }

    [Fact]
    public async Task Receita_acima_do_limite_e_recusada_sem_mostrar_o_link()
    {
        _servidor.Storage["a.colormap"] = _ => (200, new byte[LesserFunctionClient.ColorMapMaxBytes + 1]);
        _servidor.Storage["b.colormap"] = _ => (200, new byte[LesserFunctionClient.ColorMapMaxBytes]);
        var erro = await Assert.ThrowsAsync<FalhaAoObterReceitaException>(
            () => _colormap.BaixarAsync(_servidor.LinkDoStorage("a.colormap"), default));
        Assert.DoesNotContain("segredo", erro.ToString());
        Assert.Single(_servidor.PedidosDe("a.colormap"));
        Assert.Equal(LesserFunctionClient.ColorMapMaxBytes, (await _colormap.BaixarAsync(_servidor.LinkDoStorage("b.colormap"), default))!.Length);
    }
}

using System;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SharedClientSide.ServerInteraction;
using SharedClientSide.ServerInteraction.Users;
using SharedClientSide.ServerInteraction.Users.Login;
using SharedClientSide.Testes;
using Xunit;

namespace DownloadHDAvalonia.Tests;

/// <summary>
/// O caminho de download de todos os apps (RequestSasLink e DownloadBytesFromSasLink, em LesserFunctionClient.Download.cs),
/// visto de fora. Estes testes passaram primeiro no SharedClientSide 5a626d0, antes da separação feita para o colormap.
/// </summary>
public sealed class DownloadPeloLinkTests : IDisposable
{
    private const string Rota = "GetBlobSasLinkFromUserFolderInClassesContainer";
    private readonly ServidorDeMentira _servidor = new();

    public DownloadPeloLinkTests()
    {
        _servidor.RespostaDoLink = _ => (200, Link("a"));
        _servidor.Storage["a"] = _ => (200, new byte[] { 1, 2, 3 });
    }

    public void Dispose() => _servidor.Dispose();

    private string Link(string nome) => JsonConvert.SerializeObject(new { link = _servidor.LinkDoStorage(nome), fileName = nome, expiresAt = "x" });

    private static Task<LesserFunctionResult<byte[]>> Baixar(LesserFunctionClient cliente) =>
        cliente.GetBlobBytesFromUserFolderInClassesContainer("TURMA/a.txt", "");

    private int PedidosDeLink => _servidor.PedidosDe(Rota).Length;
    private int Downloads => _servidor.PedidosDe("storage").Length;

    private static void ConferirFalha(LesserFunctionResult<byte[]> r, string? codigo, string mensagem)
    {
        Assert.False(r.success);
        Assert.Null(r.Content);
        Assert.Equal(codigo, r.errorCode);
        Assert.Equal(mensagem, r.message);
    }

    [Fact]
    public async Task Caminho_feliz_uma_chamada_de_cada_com_o_envelope_de_sempre()
    {
        var r = await Baixar(_servidor.Cliente);
        Assert.True(r.success);
        Assert.Equal(new byte[] { 1, 2, 3 }, r.Content);
        var pedido = Assert.Single(_servidor.PedidosDe(Rota));
        Assert.Equal("/updown/api/v2/" + Rota, pedido.Caminho);
        Assert.Equal("Bearer " + ServidorDeMentira.TokenDeTeste, pedido.Autorizacao);
        Assert.Equal("text/plain; charset=utf-8", pedido.TipoDoConteudo);
        Assert.True(JToken.DeepEquals(JObject.FromObject(new
        {
            Token = ServidorDeMentira.TokenDeTeste, Content = "TURMA/a.txt", language = (string?)null,
        }), JObject.Parse(pedido.Corpo)));
        Assert.Null(Assert.Single(_servidor.PedidosDe("storage")).Autorizacao);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(408)]
    [InlineData(429)]
    public async Task Erro_passageiro_no_link_e_repetido(int status)
    {
        _servidor.RespostaDoLink = vez => vez <= 2 ? (status, "") : (200, Link("a"));
        Assert.True((await Baixar(_servidor.Cliente)).success);
        Assert.Equal(3, PedidosDeLink);
    }

    [Fact]
    public async Task Erro_que_nao_passa_desiste_na_quinta_tentativa()
    {
        _servidor.RespostaDoLink = _ => (503, "corpo");
        ConferirFalha(await Baixar(_servidor.Cliente), "503", "Service Unavailable");
        Assert.Equal((5, 0), (PedidosDeLink, Downloads));
    }

    // o HttpClient pode repetir sozinho um pedido em conexão reaproveitada: a contagem é um mínimo
    [Fact]
    public async Task Queda_de_rede_no_link_e_no_storage_e_repetida()
    {
        _servidor.RespostaDoLink = vez => vez <= 2 ? (ServidorDeMentira.Queda, "") : (200, Link("a"));
        _servidor.Storage["a"] = vez => vez == 1 ? (ServidorDeMentira.Queda, Array.Empty<byte>()) : (200, new byte[] { 9 });
        Assert.Equal(new byte[] { 9 }, (await Baixar(_servidor.Cliente)).Content);
        Assert.True(PedidosDeLink >= 3 && Downloads >= 2);
    }

    [Theory]
    [InlineData(400, "motivo", "Bad Request")]
    [InlineData(403, "", "Forbidden")]
    [InlineData(404, "", "Not Found")]
    [InlineData(404, "corpo do erro", "Not Found")]
    public async Task Recusa_definitiva_nao_se_repete(int status, string corpo, string mensagem)
    {
        _servidor.RespostaDoLink = _ => (status, corpo);
        ConferirFalha(await Baixar(_servidor.Cliente), status.ToString(), mensagem);
        Assert.Equal((1, 0), (PedidosDeLink, Downloads));
    }

    [Theory]
    [InlineData("")]
    [InlineData("texto")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"link\":\" \"}")]
    public async Task Resposta_sem_link_e_falha_sem_repetir(string corpo)
    {
        _servidor.RespostaDoLink = _ => (200, corpo);
        ConferirFalha(await Baixar(_servidor.Cliente), null, "Invalid response from " + Rota);
        Assert.Equal(1, PedidosDeLink);
    }

    [Theory]
    [InlineData(1, true)]  // o login novo resolve
    [InlineData(9, false)] // o servidor recusa também o novo: não entra em laço de login
    public async Task O_401_pede_um_login_novo_e_so_um(int recusas, bool consegue)
    {
        int logins = 0;
        var cliente = new LesserFunctionClient(_ =>
        {
            logins++;
            return Task.FromResult(new LoginResult(new PasswordlessUser { loginToken = "outro" }, true, ""));
        }) { loginResult = _servidor.Cliente.loginResult };
        _servidor.RespostaDoLink = vez => vez <= recusas ? (401, "") : (200, Link("a"));

        var r = await Baixar(cliente);

        Assert.Equal(consegue, r.success);
        if (!consegue) ConferirFalha(r, "401", "Unauthorized");
        Assert.Equal(1, logins);
        Assert.Equal(new[] { "Bearer " + ServidorDeMentira.TokenDeTeste, "Bearer outro" }, _servidor.PedidosDe(Rota).Select(p => p.Autorizacao));
    }

    [Fact]
    public async Task O_401_sem_tela_de_login_e_falha_imediata()
    {
        _servidor.RespostaDoLink = _ => (401, "");
        ConferirFalha(await Baixar(_servidor.Cliente), "401", "Unauthorized");
        Assert.Equal(1, PedidosDeLink);
    }

    [Fact]
    public async Task Link_recusado_pelo_storage_e_renovado_uma_vez()
    {
        _servidor.Storage["a"] = vez => vez == 1 ? (403, Array.Empty<byte>()) : (200, new byte[] { 5 });
        Assert.Equal(new byte[] { 5 }, (await Baixar(_servidor.Cliente)).Content);
        Assert.Equal((2, 2), (PedidosDeLink, Downloads));
    }

    [Fact]
    public async Task Link_recusado_sempre_para_na_segunda()
    {
        _servidor.Storage["a"] = _ => (403, Array.Empty<byte>());
        ConferirFalha(await Baixar(_servidor.Cliente), null, "Storage download failed: 403 Forbidden");
        Assert.Equal((2, 2), (PedidosDeLink, Downloads));
    }

    [Fact]
    public async Task Storage_fora_do_ar_tem_tres_tentativas_no_mesmo_link()
    {
        _servidor.Storage["a"] = _ => (500, Array.Empty<byte>());
        ConferirFalha(await Baixar(_servidor.Cliente), null, "Storage download failed: 500 InternalServerError");
        Assert.Equal((1, 3), (PedidosDeLink, Downloads));
    }

    [Fact]
    public async Task Arquivo_grande_vem_inteiro_porque_nao_ha_limite_de_tamanho()
    {
        byte[] grande = new byte[20 * 1024 * 1024]; // bem acima dos 8 MB da receita de cor
        new Random(1).NextBytes(grande);
        _servidor.Storage["a"] = _ => (200, grande);
        byte[] baixado = (await Baixar(_servidor.Cliente)).Content;
        Assert.True(grande.AsSpan().SequenceEqual(baixado));
        Assert.Equal((1, 1), (PedidosDeLink, Downloads));
    }

    [Fact]
    public async Task Resposta_lenta_nao_e_cancelada()
    {
        _servidor.RespostaDoLink = _ => { Task.Delay(1500).Wait(); return (200, Link("a")); };
        _servidor.Storage["a"] = _ => { Task.Delay(1500).Wait(); return (200, new byte[] { 1 }); };
        Assert.True((await Baixar(_servidor.Cliente)).success);
        Assert.Equal((1, 1), (PedidosDeLink, Downloads));
    }

    [Fact]
    public async Task Link_que_nao_e_endereco_e_falha_sem_download()
    {
        _servidor.RespostaDoLink = _ => (200, "{\"link\":\"nada\"}");
        ConferirFalha(await Baixar(_servidor.Cliente), null, "Storage download failed: invalid link");
        Assert.Equal((1, 0), (PedidosDeLink, Downloads));
    }
}

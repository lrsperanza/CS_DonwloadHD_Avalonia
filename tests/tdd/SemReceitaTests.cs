using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DownloadHDAvalonia.Services;
using SharedClientSide.ServerInteraction;
using SharedClientSide.Testes;
using Xunit;

namespace DownloadHDAvalonia.Tests;

/// <summary>
/// O que o app já fazia antes da receita: estes testes passaram primeiro no código da main (e886917), sem mudança
/// nenhuma, e têm de continuar passando iguais. A fórmula 2.0 e o PNG mudaram depois, de propósito: ver
/// DefeitosCorrigidosTests.
/// </summary>
public class SemReceitaTests
{
    [Theory]
    [InlineData(null, null, true)]
    [InlineData(true, "1.0", true)]
    [InlineData(true, "2.0", false)] // o usuário escolheu a original
    public async Task Foto_que_nao_leva_cor_sai_com_os_bytes_do_servidor(bool? tratamento, string? versao, bool prefereTratada)
    {
        using var lote = new Lote(tratamento, versao);
        await lote.Baixar(prefereTratada);
        bool tratada = tratamento == true && prefereTratada;
        Assert.Equal(tratada ? lote.Tratada : lote.Original, lote.Gravada(Lote.Evento));
        Assert.Equal(tratada ? lote.Tratada : lote.Original, lote.Gravada(Lote.Reconhecimento));
    }

    [Fact]
    public async Task A_formula_antiga_entra_na_foto_2_0_que_tem_ajuste()
    {
        using var lote = new Lote(true, "2.0");
        await lote.Baixar(prefereTratada: true);
        Assert.Equal(lote.ComFormulaAntiga(), lote.Gravada(Lote.Evento)); // tem ColorCorrectionData
        Assert.Equal(lote.Tratada, lote.Gravada(Lote.Reconhecimento)); // não tem
    }
}

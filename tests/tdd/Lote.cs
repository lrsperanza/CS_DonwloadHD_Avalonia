using System;
using System.IO;
using System.Threading.Tasks;
using DownloadHDAvalonia.Services;
using Newtonsoft.Json;
using SharedClientSide.ServerInteraction;
using SharedClientSide.Testes;
using Xunit;

// o LesserFunctionClient guarda endereço e login em estáticos: um teste por vez
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DownloadHDAvalonia.Tests;

/// <summary>Uma turma de duas fotos num servidor de mentira e uma pasta temporária para o app baixar nela.</summary>
internal sealed class Lote : IDisposable
{
    public const string Evento = "1.Eventos/Baile/ANT_4460.jpg", Reconhecimento = "2.Reconhecimentos/FULANO - C123.JPG";
    private static readonly TreatmentAdjusts Ajuste = new() { linearSaturation = 1.3f, exposure = 1.1f, contrast = 1.2f };

    private readonly ProfessionalTask _turma;
    private readonly DirectoryInfo _pasta = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "download-hd-" + Guid.NewGuid()));

    public Lote(bool? tratamento, string? versao, byte[]? tratada = null)
    {
        Tratada = tratada ?? Fotos.Jpeg(2);
        Servidor.Fotos[Evento] = Servidor.Fotos[Reconhecimento] = (Original, Tratada);
        Servidor.Listagem.Add(new { ShortPath = "Baile/ANT_4460.jpg", ColorCorrectionData = JsonConvert.SerializeObject(Ajuste) });
        Servidor.Listagem.Add(new { ShortPath = "FULANO - C123.JPG" });
        _turma = new ProfessionalTask("p", "e", ServidorDeMentira.Turma) { AutoTreatment = tratamento, AutoTreatmentVersion = versao };
    }

    public ServidorDeMentira Servidor { get; } = new();

    public byte[] Original { get; } = Fotos.Jpeg(1);

    /// <summary>A versão do servidor com a melhoria facial, ainda sem correção de cor.</summary>
    public byte[] Tratada { get; }

    public DownloadHDPhotosInBatchService Servico { get; } = new();

    public Task<DownloadHDPhotosInBatchService.DownloadAllPhotosResult> Baixar(bool prefereTratada, bool comprimir = true) =>
        Servico.DownloadAllPhotosInClass(_turma, _pasta, "", _ => { }, prefereTratada, comprimir);

    public byte[] ComFormulaAntiga() => ColorCorrection.ImageProcessor.ProcessImage(Tratada, Ajuste);

    public byte[] Gravada(string caminho) => File.ReadAllBytes(Path.Combine(_pasta.FullName, caminho));

    /// <summary>Deixa no lugar da foto um resto de poucos bytes, como o de um download interrompido.</summary>
    public void Estragar(string caminho) => File.WriteAllBytes(Path.Combine(_pasta.FullName, caminho), new byte[] { 1, 2, 3 });

    public string[] Arquivos() => Directory.GetFiles(_pasta.FullName, "*", SearchOption.AllDirectories);

    public void Dispose()
    {
        Servidor.Dispose();
        _pasta.Delete(recursive: true);
    }
}

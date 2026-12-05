using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>
/// CFG-02c: desde a trava, a liberação exige ao menos um caso de teste passando. Estes apoios dão ao rascunho de um teste um cenário de referência e o promovem
/// pela API (o servidor calcula, o teste só devolve a assinatura que a tela devolveria).
/// </summary>
internal static class CaseSupport
{
    public static object Scenario(params (string Key, string Value)[] answers) => new
    {
        id = (Guid?)null, name = "Obra de referência", notes = (string?)null, answers = answers.Select(a => new { key = a.Key, value = a.Value }).ToArray(), expected = Array.Empty<object>(),
    };

    /// <summary>Promove o primeiro cenário do rascunho salvo (<paramref name="saved"/> é a revisão devolvida pelo salvar) e devolve a versão nova da revisão.</summary>
    public static async Task<uint> PromoteFirstAsync(HttpClient owner, string revisionUrl, JsonElement saved)
    {
        var scenario = saved.GetProperty("definition").GetProperty("scenarios")[0].GetProperty("id").GetGuid();
        var run = await owner.PostAsJsonAsync($"{revisionUrl}/test-cases/run", new { scenarioId = scenario });
        run.StatusCode.Should().Be(HttpStatusCode.OK, await run.Content.ReadAsStringAsync());
        var signature = (await run.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("results")[0].GetProperty("signature").GetString();
        var promoted = await owner.PostAsJsonAsync($"{revisionUrl}/scenarios/{scenario}/promote", new { version = saved.GetProperty("version").GetUInt32(), source = (string?)null, signature });
        promoted.StatusCode.Should().Be(HttpStatusCode.OK, await promoted.Content.ReadAsStringAsync());
        return (await promoted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetUInt32();
    }
}

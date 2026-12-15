using BemAqui.BuildingBlocks.Security;

namespace BemAqui.Integration.Tests;

/// <summary>
/// Códigos do aplicativo autenticador em sequência para os testes de 2FA por ação. O servidor aceita o passo anterior, o atual e o próximo e recusa
/// um passo igual ou anterior ao último usado; então cada código usa um passo maior que o anterior e sempre dentro da janela de quando a requisição
/// chega:
/// <list type="bullet">
/// <item>o passo anterior só é usado com folga de 10 s até a virada (senão sairia da janela no meio da requisição); perto da virada, usa o atual;</item>
/// <item>quando a sequência já chegou ao passo seguinte (três códigos no mesmo intervalo), espera o intervalo virar em vez de mandar um passo fora da janela.</item>
/// </list>
/// </summary>
public sealed class TestAuthenticator(byte[] secret)
{
    private const double Margin = 10;

    private long _last = long.MinValue;

    /// <summary>O último passo aceito foi zerado no banco (anti-replay): a sequência recomeça.</summary>
    public void Forget() => _last = long.MinValue;

    public string Next()
    {
        while (true)
        {
            var now = DateTimeOffset.UtcNow;
            var current = Totp.StepAt(now);
            var left = Totp.StepSeconds - (now.ToUnixTimeMilliseconds() % (Totp.StepSeconds * 1000L)) / 1000.0;
            var floor = left < Margin ? current : current - 1;
            var step = Math.Max(_last + 1, floor);
            if (step <= current + 1)
            {
                _last = step;
                return Totp.Code(secret, step);
            }

            Thread.Sleep(TimeSpan.FromSeconds(left + 0.2));
        }
    }
}

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>Limites de texto e de tamanho do cadastro (story CFG-01b). Os do motor (perguntas, tabelas, linhas) ficam em <c>EngineLimits</c>.</summary>
public static class RegistryLimits
{
    public const int CodeMax = 20;

    public const int NameMax = 100;

    public const int DescriptionMax = 500;

    public const int NoticeMax = 500;

    public const int LabelMax = 80;

    public const int UnitMax = 12;

    public const int GroupMax = 40;

    public const int HelpMax = 200;

    public const int NotesMax = 300;

    /// <summary>Casas decimais de uma constante técnica.</summary>
    public const int ConstantDecimals = 6;

    /// <summary>Teto de grandeza de um número digitado (constante, mínimo, máximo, célula): 12 dígitos inteiros.</summary>
    public const decimal NumberCeiling = 999_999_999_999m;

    /// <summary>Corpo da requisição de salvar (revisão A-3): 2 MB; acima, 413.</summary>
    public const int MaxBodyBytes = 2 * 1024 * 1024;

    /// <summary>Erros devolvidos de uma vez (o resto é cortado: o corpo de resposta não cresce com o ataque).</summary>
    public const int MaxErrors = 100;
}

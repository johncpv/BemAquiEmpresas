namespace BemAqui.Commercial.Infrastructure;

/// <summary>EXE-05a CA 1: <c>trigger_stage_code</c> preenchido se e só se o gatilho é <c>StageCompleted</c> (orçamento, contrato e aditivo).</summary>
internal static class MilestoneStageCheck
{
    public const string Sql = "(trigger_stage_code IS NOT NULL) = (trigger_event IS NOT DISTINCT FROM 'StageCompleted')";
}

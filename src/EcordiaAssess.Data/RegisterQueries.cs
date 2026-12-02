using System.Linq.Expressions;

namespace EcordiaAssess.Data;

public static class RegisterQueries
{
    /// <summary>
    /// The register entries that can be chosen (Core.RegisterRules.Selectable, as a query), plus any already chosen.
    /// Every standard; an aim once its regulation start date has passed or, with none, its operational start date.
    /// </summary>
    public static Expression<Func<RegisterEntry, bool>> Selectable(DateOnly today, IReadOnlyCollection<string>? chosen = null)
    {
        var mine = chosen ?? [];
        return r => mine.Contains(r.Code) || r.Kind == "standard"
            || (r.RegulationStartDate != null ? r.RegulationStartDate <= today : r.OperationalStartDate != null && r.OperationalStartDate <= today);
    }
}

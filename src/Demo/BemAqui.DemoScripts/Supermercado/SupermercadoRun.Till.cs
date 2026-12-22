using BemAqui.DemoScripts.Retail;
using BemAqui.HR.Application;
using BemAqui.Identity.Application;
using BemAqui.Identity.Application.Shopfloor;
using BemAqui.Pos.Application;
using BemAqui.BuildingBlocks.Paging;

namespace BemAqui.DemoScripts.Supermercado;

internal sealed partial class SupermercadoRun
{
    /// <summary>Quem opera cada caixa (o primeiro nome, para achar o usuário entre os operadores da loja): o caixa 01 é o do usuário caixa@.</summary>
    private static readonly string[] OperatorNames = ["Marta", "Bruna", "Caio"];

    private const string DemoHost = RetailCounter.DemoHost;

    /// <summary>Os aparelhos dos três caixas, registrados de novo quando a cadeia em memória não é a do aparelho ativo (outro processo, modelo restaurado).</summary>
    private async Task<IReadOnlyList<TillState>> TillsAsync()
    {
        As(RetailDemo.Owner);
        var store = await StoreAsync();
        var devices = Get<RegisterDeviceService>();
        var tills = new List<TillState>();
        foreach (var register in store.Registers.Where(r => r.IsActive).OrderBy(r => r.Number))
        {
            if (!(RetailTill.TryGet(day.TenantId, register.Id, out var state) && RetailTill.IsCurrent(state, register)))
            {
                state = await RetailTill.RegisterAsync(devices, day.TenantId, day.UserId(RetailDemo.Owner), store.Code, store.Id, register.Id, register.Number, ct);
            }

            tills.Add(state);
        }

        return tills;
    }

    private async Task<Guid> OperatorOfAsync(TillState till, int position)
    {
        var operators = Ok(await Get<PosPinService>().OperatorsAsync(till.Identity, ct), "operadores do caixa " + till.RegisterNumber);
        return operators.Operators.FirstOrDefault(o => o.DisplayName.Contains(OperatorNames[position], StringComparison.OrdinalIgnoreCase))?.UserId
            ?? throw new InvalidOperationException("Roteiro do supermercado: operador do caixa não encontrado: " + OperatorNames[position]);
    }

    /// <summary>
    /// Caixas, operadores e PIN do primeiro dia: o usuário caixa@ cria o próprio PIN, o gerente (vendas@) cria o PIN de supervisor e o código sem internet, e
    /// os dois operadores sem e-mail entram com o PIN inicial e trocam.
    /// </summary>
    private async Task SeedTillsAsync()
    {
        As(RetailDemo.Owner);
        var store = await StoreAsync();
        var pins = Get<PosPinService>();
        Ok(await pins.SetMineAsync(day.UserId(RetailDemo.Cashier), true, new SetPosPinInput(RetailDemo.OperatorPin, RetailDemo.OperatorPin), ct), "PIN do caixa@");
        await RetailCounter.SupervisorAsync(pins, Get<PosOfflineAccessService>(), day.UserId(RetailDemo.Manager), ct);

        var group = (await Get<GroupService>().ListAsync(ct)).First(g => g.Name == "Caixa com sangria").Id;
        var employees = Get<EmployeeService>();
        var created = new List<Guid>();
        foreach (var name in new[] { "Bruna Exemplo", "Caio Amostra" })
        {
            var employee = (await employees.ListAsync(new EmployeeListQuery(name, null, null), new PageRequest(1, 10), ct)).Items.First(e => e.Name == name);
            created.Add(Ok(await Get<OperationUserService>().CreateAsync(new CreateOperationUserRequest(name, [group], [store.Id], RetailDemo.InitialPin, RetailDemo.InitialPin, employee.Id),
                day.UserId(RetailDemo.Owner), ct), "operador " + name).Id);
        }

        var tills = await TillsAsync();
        var operators = new[] { day.UserId(RetailDemo.Cashier), created[0], created[1] };
        for (var i = 0; i < tills.Count && i < operators.Length; i++)
        {
            var input = i == 0 ? new PosPinLoginInput(operators[i], RetailDemo.OperatorPin) : new PosPinLoginInput(operators[i], RetailDemo.InitialPin, RetailDemo.OperatorPin, RetailDemo.OperatorPin);
            Ok(await pins.LoginAsync(tills[i].Identity, input, DemoHost, null, ct), "primeira entrada no caixa " + tills[i].RegisterNumber);
        }
    }

    /// <summary>Entrada por PIN dos operadores do dia (a sessão por PIN vale 12 horas).</summary>
    private async Task<IReadOnlyList<Guid>> LoginOperatorsAsync(IReadOnlyList<TillState> tills)
    {
        day.At(7, 30);
        var pins = Get<PosPinService>();
        var ids = new List<Guid>();
        for (var i = 0; i < tills.Count; i++)
        {
            var operatorId = await OperatorOfAsync(tills[i], i);
            Ok(await pins.LoginAsync(tills[i].Identity, new PosPinLoginInput(operatorId, RetailDemo.OperatorPin), DemoHost, null, ct), "entrada no caixa " + tills[i].RegisterNumber);
            ids.Add(operatorId);
        }

        return ids;
    }

    /// <summary>Instante do dia (hora de São Paulo, em minutos desde a meia-noite) em UTC.</summary>
    private DateTimeOffset AtMinute(int minute, int second = 0) => RetailCounter.AtMinute(day.Date, minute, second);

    private void AdvanceTo(DateTimeOffset at) => RetailCounter.AdvanceTo(day, at);
}

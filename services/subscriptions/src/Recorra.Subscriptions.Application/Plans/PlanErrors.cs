using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Application.Results;
using Recorra.Subscriptions.Domain.Plans;

namespace Recorra.Subscriptions.Application.Plans;

/// <summary>Catálogo de erros de planos: códigos estáveis, que fazem parte do contrato da API.</summary>
public static class PlanErrors
{
    public static Error NotFound(PlanId planId) =>
        Error.NotFound("plan_not_found", $"Plano {planId} não encontrado.");
}
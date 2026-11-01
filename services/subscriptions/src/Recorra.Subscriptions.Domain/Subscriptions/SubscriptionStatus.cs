using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Recorra.Subscriptions.Domain.Subscriptions;

public enum SubscriptionStatus
{
    /// <summary>Período de avaliação gratuito.</summary>
    Trialing = 1,

    /// <summary>Em dia.</summary>
    Active = 2,

    /// <summary>Inadimplente: fatura vencida e não paga (a régua de cobrança está em andamento).</summary>
    PastDue = 3,

    /// <summary>Acesso suspenso por inadimplência prolongada; reativa ao pagar.</summary>
    Suspended = 4,

    /// <summary>Encerrada. Estado final.</summary>
    Canceled = 5,
}
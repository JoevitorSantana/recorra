using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Recorra.BuildingBlocks.Application.Abstractions;

/// <summary>
/// Confirma, de forma atômica, todas as alterações feitas durante um caso de uso.
/// Implementado na Infra (Parte 3) com EF Core.
/// </summary>
public interface IUnitOfWork
{
    Task CommitAsync(CancellationToken cancellationToken);
}
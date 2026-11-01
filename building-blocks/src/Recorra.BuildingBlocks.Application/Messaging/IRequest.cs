using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Recorra.BuildingBlocks.Application.Results;

namespace Recorra.BuildingBlocks.Application.Messaging;

/// <summary>
/// Pedido enviado ao mediator. Todo caso de uso responde com Result ou Result&lt;T&gt;:
/// a restrição garante isso em tempo de compilação.
/// </summary>
public interface IRequest<TResponse>
    where TResponse : Result, IResultFactory<TResponse>
{
}

/// <summary>Marcador de comandos: usado pelo UnitOfWorkBehavior para decidir o commit.</summary>
public interface IBaseCommand
{
}

/// <summary>Comando sem valor de retorno.</summary>
public interface ICommand : IRequest<Result>, IBaseCommand
{
}

/// <summary>Comando que devolve um valor (por exemplo, o recurso criado).</summary>
public interface ICommand<TResponse> : IRequest<Result<TResponse>>, IBaseCommand
{
}

/// <summary>Consulta: nunca altera estado.</summary>
public interface IQuery<TResponse> : IRequest<Result<TResponse>>
{
}
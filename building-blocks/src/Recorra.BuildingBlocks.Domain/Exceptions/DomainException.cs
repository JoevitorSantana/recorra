using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Recorra.BuildingBlocks.Domain.Exceptions;

/// <summary>
/// Violação de uma regra de negócio (invariante do domínio).
/// </summary>
public class DomainException : Exception
{
    public DomainException(string message) : base(message) { }
}
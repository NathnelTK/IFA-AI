using System.Threading;
using System.Threading.Tasks;
using IFA.Domain.Entities;

namespace IFA.Application.Common.Interfaces
{
    /// <summary>
    /// Extracts bounded public text; Studio may retain supported media as a reference
    /// without treating it as evidence. Caller cancellation propagates.
    /// </summary>
    public interface ISourceIngestionService
    {
        Task IngestAsync(ProjectSource source, CancellationToken ct = default, bool allowMediaReference = false);
    }
}

using System;
using System.Threading.Tasks;
using EchoProtocol.Salvage;
namespace EchoProtocol.Networking.Authority
{
    public sealed partial class MatchAuthorityRuntime
    {
        public async Task<(string StateJson, bool RetirementConfirmed, string RulesVersion, string RulesJson)> LoadSalvageCloudAsync(string localFailedMatch)
        {
            if (_api == null) throw new InvalidOperationException("Chưa kết nối dịch vụ lưu tiến độ.");
            bool retirementConfirmed = false;
            if (Guid.TryParse(localFailedMatch, out var failedMatch))
            {
                var retired = await _api.RetireSalvageCheckpointAsync(failedMatch);
                retirementConfirmed = retired?.IsSuccess == true;
            }
            await _api.RecoverSalvageRewardsAsync();
            var response = await _api.GetSalvageCheckpointAsync(MatchId);
            if (response == null || !response.IsSuccess || response.Data?.data == null)
                throw new InvalidOperationException("Không tải được tiến độ. Kiểm tra kết nối hoặc cập nhật backend.");

            var checkpoint = response.Data.data;
            return (GetRestorableSalvageState(checkpoint, retirementConfirmed ? failedMatch : Guid.Empty),
                retirementConfirmed, checkpoint.rulesVersion, checkpoint.rulesJson);
        }

        private static string GetRestorableSalvageState(MatchAuthorityApiService.SalvageCloudState checkpoint, Guid failedMatch) =>
            checkpoint.failed || failedMatch != Guid.Empty && Guid.TryParse(checkpoint.matchId, out var match) && match == failedMatch
                ? string.Empty : checkpoint.stateJson ?? string.Empty;

        public async Task<bool> SaveSalvageCloudAsync(string json,long revision,bool failed)
        {
            if(!HasBinding||!IsHostBinding||_api==null||!TryBuildMatchResultRequest(out var result))return false;
            result.outcome=!failed&&result.salvageCompletedLevels>0?"WIN":"LOSE";result.objectiveCompletion=result.salvageCompletedLevels>0?1:0;
            var response=await _api.SaveSalvageCheckpointAsync(MatchId,json,revision,failed,result);
            return response!=null&&response.IsSuccess;
        }
    }
}

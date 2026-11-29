using System.Threading.Tasks;
using EchoProtocol.Salvage;
namespace EchoProtocol.Networking.Authority
{
    public sealed partial class MatchAuthorityRuntime
    {
        public async Task<string> LoadSalvageCloudAsync(string localFailedMatch)
        {
            if(_api==null)throw new System.InvalidOperationException("Chưa kết nối dịch vụ lưu tiến độ.");
            if(System.Guid.TryParse(localFailedMatch,out var retiredMatch))
            {
                var retired=await _api.RetireSalvageCheckpointAsync(retiredMatch);
                if(retired==null||!retired.IsSuccess)throw new System.InvalidOperationException("Không thể đóng chuyến cũ. Kiểm tra kết nối và cập nhật backend.");
            }
            // A failed recovery never authorizes local data; it is retried on the next load.
            await _api.RecoverSalvageRewardsAsync();
            var response=await _api.GetSalvageCheckpointAsync();
            if(response==null||!response.IsSuccess||response.Data?.data==null)throw new System.InvalidOperationException("Không tải được tiến độ. Kiểm tra kết nối hoặc cập nhật backend.");
            var checkpoint = response.Data.data;
            return checkpoint.failed
                || System.Guid.TryParse(localFailedMatch, out var failed)
                    && System.Guid.TryParse(checkpoint.matchId, out var match) && failed == match
                ? "" : checkpoint.stateJson ?? "";
        }
        public async Task<bool> SaveSalvageCloudAsync(string json,long revision,bool failed)
        {
            if(!HasBinding||!IsHostBinding||_api==null||!TryBuildMatchResultRequest(out var result))return false;
            result.outcome=!failed&&result.salvageCompletedLevels>0?"WIN":"LOSE";result.objectiveCompletion=result.salvageCompletedLevels>0?1:0;
            var response=await _api.SaveSalvageCheckpointAsync(MatchId,json,revision,failed,result);
            return response!=null&&response.IsSuccess;
        }
    }
}

using System.Threading.Tasks;
using UnityEngine.Purchasing;

namespace CoffeeBean
{
    /// <summary>
    /// **有界**指数退避重试策略：最多尝试 <c>maxAttempts</c> 次，间隔 base × factor^n（封顶 maxDelay）。
    ///
    /// 为什么不直接用 Unity 自带的 <see cref="ExponentialBackOffRetryPolicy"/>：
    /// 它的 <c>ShouldRetry</c> **永远返回 true**（间隔封顶 30s，但尝试次数没有上限）。
    /// 商品一直拉不到时 <c>OnProductsFetchFailed</c> 永远不会回调 —— 业务既拿不到"失败"信号，
    /// 也没法把状态机切到 Failed 再按自己的节奏重试（真机表现就是"启动没拉到，之后再无动静"）。
    ///
    /// 本策略在 N 次之后明确放弃，让失败可见、可重试。
    /// 注意：Unity IAP 仅在失败描述 <c>IsRetryable</c> 为 true 时才会走重试。
    /// </summary>
    public sealed class StoreRetryPolicy : IRetryPolicy
    {
        private readonly int _maxAttempts;
        private readonly int _baseDelayMs;
        private readonly int _maxDelayMs;
        private readonly float _factor;

        /// <param name="maxAttempts">最多尝试次数（含首次）；1 = 不重试。默认 3。</param>
        /// <param name="baseDelayMs">首次重试前等待的毫秒数。默认 1000。</param>
        /// <param name="maxDelayMs">单次等待上限（毫秒）。默认 8000。</param>
        /// <param name="factor">退避倍数。默认 2。</param>
        public StoreRetryPolicy(int maxAttempts = 3, int baseDelayMs = 1000, int maxDelayMs = 8000, float factor = 2f)
        {
            _maxAttempts = maxAttempts < 1 ? 1 : maxAttempts;
            _baseDelayMs = baseDelayMs < 0 ? 0 : baseDelayMs;
            _maxDelayMs = maxDelayMs < _baseDelayMs ? _baseDelayMs : maxDelayMs;
            _factor = factor < 1f ? 1f : factor;
        }

        /// <summary>最多尝试次数（含首次）。</summary>
        public int MaxAttempts => _maxAttempts;

        /// <summary>
        /// 第 <c>info.NumberOfAttempts</c> 次尝试失败后是否再试一次。
        /// 返回 true 前先等待退避时间，避免把商店打爆。
        /// </summary>
        public async Task<bool> ShouldRetry(IRetryPolicyInformation info)
        {
            int attempts = info == null ? 0 : info.NumberOfAttempts;

            // 已经用满次数（NumberOfAttempts 是"已尝试次数"）→ 放弃，让 OnProductsFetchFailed 回调出去
            if (attempts >= _maxAttempts) return false;

            int delay = ComputeDelay(attempts);
            if (delay > 0) await Task.Delay(delay);
            return true;
        }

        private int ComputeDelay(int attempts)
        {
            // attempts 从 1 开始：第 1 次重试等 base，第 2 次等 base × factor……
            double delay = _baseDelayMs * System.Math.Pow(_factor, System.Math.Max(0, attempts - 1));
            return delay >= _maxDelayMs ? _maxDelayMs : (int)delay;
        }
    }
}

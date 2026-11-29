using UnityEngine;

namespace TaoTie
{
    public partial class BulletMove: MoveStrategy<ConfigBulletMove>
    {
        private NumericComponent nc => parent.GetComponent<NumericComponent>();
        public override bool OverrideUpdate => false;
        public bool IsStart { get;private set; }
        /// <summary>
        /// 延时启动的间隔时间
        /// </summary>
        private int delay;

        /// <summary>
        /// 延时到什么时间启动
        /// </summary>
        private long delayTillTime;

        private long startTime;

        private float acceleration;
        
        protected override void InitInternal()
        {
            IsStart = false;
            delay = config.Delay;
            if (delay >= 0)
            {
                OnStart();
            }
        }

        protected override void UpdateInternal()
        {
            long nowtime = GameTimerManager.Instance.GetTimeNow();
            
            #region 延迟启动
            int delay = this.delay;
            if (this.delay > 0 && delayTillTime <= 0)
            {
                delayTillTime = nowtime + delay;
            }

            if (nowtime < delayTillTime)
            {
                return;
            }
            
            delayTillTime = 0;
            this.delay = 0;
            #endregion
            OnStart();
            float speed;
            if (config.AccelerationTime < 0)
            {
                speed = config.Speed + (nowtime - startTime) * acceleration;
            }
            else
            {
                speed = config.Speed + Mathf.Min(config.AccelerationTime, nowtime - startTime) * acceleration;
            }
            speed = Mathf.Clamp(speed, config.MinSpeed, config.MaxSpeed);

            nc.Set(NumericType.SpeedBase, speed);
            // 方向与朝向一起定，且 Direction 直接取「指向锁定目标」的单位向量，
            // 不再经 parent.Forward 中转：Rotation 只要被任何转向逻辑改写，Forward 就会跟着飘。
            var dir = ResolveDirection();
            moveComponent.CharacterInput.Direction = dir;
            moveComponent.CharacterInput.RotateSpeed = config.AnglerVelocity.Resolve(parent, null);
            moveComponent.CharacterInput.MotionDirection = MotionDirection.Forward;
        }

        /// <summary>
        /// 决定本帧的位移方向：有锁定目标就指过去，没有就沿当前朝向直飞。
        ///
        /// 锁定状态只有一份：<see cref="BulletComponent.TargetId"/>（&gt; 0 才锁）。
        /// 没锁定的子弹（散弹、直线弹）走的还是原来的直飞逻辑，行为不变。
        /// 直接写 Rotation 而不是走 RotateSpeed：子弹要「贴脸必中」，角速度限制会让高速弹绕圈追不上。
        /// 目标已消失时不动朝向，自毁由 BulletComponent 负责。
        /// </summary>
        private Vector3 ResolveDirection()
        {
            if (!BulletComponent.TryGetLockTargetId(parent, out var targetId))
                return parent.Forward.normalized;

            var target = parent.Parent?.Get<Entity>(targetId) as SceneEntity;
            if (target == null || target.IsDispose)
                return parent.Forward.normalized;

            var aim = ResolveAimPoint(target);
            var delta = aim - parent.Position;
            if (delta.sqrMagnitude < 1e-6f) return parent.Forward.normalized;

            // 只把 yaw 写回 Rotation：SceneEntity.Rotation 的契约恒为水平朝向
            // （见 MoveComponent.CalculateLookDirection / ForceLookAt，都是先抹掉 y 再 LookRotation）。
            // 这里塞带俯仰的四元数会让模型低头、并污染所有 Rotation * 偏移 的计算；
            // 垂直分量只走 Direction，不影响朝向。
            var yaw = new Vector3(delta.x, 0f, delta.z);
            if (yaw.sqrMagnitude > 1e-6f) parent.Rotation = Quaternion.LookRotation(yaw, Vector3.up);

            return delta.normalized;
        }

        /// <summary>
        /// 瞄准点：目标身体中心，而不是 <see cref="SceneEntity.Position"/>。
        /// Position 是脚底原点，塔/枪口的出生高度通常比它高，直接瞄原点子弹会朝地面扎下去
        /// （日志实测：枪口 y=0.59、敌人原点 y=0.28，0.7m 距离内俯角 26°，看着就是"往地里飞"）。
        /// 取 ModelHeight 的一半与 AI 取"眼睛高度"（Position + ModelHeight）保持同一套口径。
        /// </summary>
        private static Vector3 ResolveAimPoint(SceneEntity target)
        {
            var aim = target.Position;
            // ModelHeight 在 Actor 上（与 TriggerComponent 的 ModelHeight 检测同一来源）
            if (target is Actor actor && actor.ConfigActor?.Common != null)
                aim.y += actor.ConfigActor.Common.ModelHeight * 0.5f;
            return aim;
        }

        private void OnStart()
        {
            if (this.IsStart) return;
            IsStart = true;

            delayTillTime = 0;
            delay = 0;
            acceleration = config.Acceleration.Resolve(parent, null);
            startTime = GameTimerManager.Instance.GetTimeNow();
        }

        protected override void DisposeInternal()
        {
            IsStart = false;
            delay = 0;
            delayTillTime = 0;
            startTime = 0;
            acceleration = 0;
        }
    }
}
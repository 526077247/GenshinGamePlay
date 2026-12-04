using System;

namespace TaoTie
{
    /// <summary>
    /// 所有组件都是从池子中取的，回收时一定要通过Destroy方法将数据清掉
    /// </summary>
    public abstract class Component : IDisposable
    {
        [Timer(TimerType.RemoveComponent)]
        public class RemoveComponent: ATimer<Component>
        {
            public override void Run(Component c)
            {
                try
                {
                    c.parent.RemoveComponent(c);
                }
                catch (Exception ex)
                {
                    Log.Error(ex);
                }
            }
        }
        protected Entity parent { get; private set; }
        public long Id => parent != null ? parent.Id : 0;
        private long timerId;

        /// <summary>
        /// 组件多例的 name（<c>Entity.AddComponent&lt;T&gt;(name, …)</c> 写入）。
        /// 无 name 的单例轨道为空串 ""。由 Entity 在挂载时写入、AfterDestroy 时重置，
        /// 供 Dispose / RemoveComponent 反查实例挂在哪个轨道（多例轨道必须靠它定位）。
        /// </summary>
        internal string Name { get; set; }

        public void BeforeInit(Entity entity)
        {
            IsDispose = false;
            parent = entity;
        }
        public void AfterInit()
        {
            if(this is IUpdate updater)
                timerId = GameTimerManager.Instance.NewFrameTimer(TimerType.ComponentUpdate, updater);
            if (this is IFixedUpdate fixedUpdate)
                CodeLoader.Instance.FixedUpdate += fixedUpdate.FixedUpdate;
            if (this is ILateUpdate lateUpdate)
                CodeLoader.Instance.LateUpdate += lateUpdate.LateUpdate;
        }
        public void BeforeDestroy()
        {
            IsDispose = true;
            if (this is IFixedUpdate fixedUpdate)
                CodeLoader.Instance.FixedUpdate -= fixedUpdate.FixedUpdate;
            if (this is ILateUpdate lateUpdate)
                CodeLoader.Instance.LateUpdate -= lateUpdate.LateUpdate;
            GameTimerManager.Instance?.Remove(ref timerId);
        }
        public void AfterDestroy()
        {
            parent = null;
            Name = null;
            ObjectPool.Instance.Recycle(this);
        }

        public bool IsDispose { get; private set; }

        public void Dispose()
        {
            if (IsDispose) return;
            BeforeDestroy();
            (this as IComponentDestroy)?.Destroy();
            if (parent != null)
            {
                parent.RemoveComponent(this);
            }
            AfterDestroy();
        }

        public T GetParent<T>() where T : Entity
        {
            return parent as T;
        }

        public T GetComponent<T>() where T : Component, IComponentDestroy
        {
            return parent?.GetComponent<T>();
        }
    }
}
using System;
using System.Collections.Generic;

namespace TaoTie
{
    public class ManagerProvider
    {
        private ManagerProvider()
        {
            allManagers = new LinkedList<object>();
            managersDictionary = new UnOrderDoubleKeyDictionary<Type,string, object>();
            updateManagers = new LinkedList<IUpdate>();
            lateUpdateManagers = new LinkedList<ILateUpdate>();
            fixedUpdateManagers = new LinkedList<IFixedUpdate>();
        }
        static ManagerProvider Instance { get; } = new ManagerProvider();
        
        UnOrderDoubleKeyDictionary<Type,string, object> managersDictionary;
        private LinkedList<object> allManagers;
        private LinkedList<IUpdate> updateManagers;
        private LinkedList<ILateUpdate> lateUpdateManagers;
        private LinkedList<IFixedUpdate> fixedUpdateManagers;
        public static T GetManager<T>(string name = "") where T :class,IManagerDestroy
        {
            var type = TypeInfo<T>.Type;
            if (!Instance.managersDictionary.TryGetValue(type, name, out var res))
            {
                return null;
            }
            return res as T;
        }
        public static T RegisterManager<T>(string name = "") where T :class,IManager
        {
            var type = TypeInfo<T>.Type;
            if (!Instance.managersDictionary.TryGetValue(type, name, out var res))
            {
                res = Activator.CreateInstance(type) as T;
                (res as T).Init();
                if (res is IUpdate u)
                {
                    Instance.updateManagers.AddLast(u);
                }
                if (res is ILateUpdate lu)
                {
                    Instance.lateUpdateManagers.AddLast(lu);
                }
                if (res is IFixedUpdate fu)
                {
                    Instance.fixedUpdateManagers.AddLast(fu);
                }
                Instance.managersDictionary.Add(type,name,res);
                Instance.allManagers.AddLast(res);
            }
            return res as T;
        }
        public static T RegisterManager<T,P1>(P1 p1,string name = "") where T :class,IManager<P1>
        {
            var type = TypeInfo<T>.Type;
            if (!Instance.managersDictionary.TryGetValue(type, name, out var res))
            {
                res = Activator.CreateInstance(type) as T;
                (res as T).Init(p1);
                if (res is IUpdate u)
                {
                    Instance.updateManagers.AddLast(u);
                }
                if (res is ILateUpdate lu)
                {
                    Instance.lateUpdateManagers.AddLast(lu);
                }
                if (res is IFixedUpdate fu)
                {
                    Instance.fixedUpdateManagers.AddLast(fu);
                }
                Instance.managersDictionary.Add(type,name,res);
                Instance.allManagers.AddLast(res);
            }
            return res as T;
        }
        public static T RegisterManager<T,P1,P2>(P1 p1,P2 p2,string name = "") where T :class,IManager<P1,P2>
        {
            var type = TypeInfo<T>.Type;
            if (!Instance.managersDictionary.TryGetValue(type, name, out var res))
            {
                res = Activator.CreateInstance(type) as T;
                (res as T).Init(p1, p2);
                if (res is IUpdate u)
                {
                    Instance.updateManagers.AddLast(u);
                }
                if (res is ILateUpdate lu)
                {
                    Instance.lateUpdateManagers.AddLast(lu);
                }
                if (res is IFixedUpdate fu)
                {
                    Instance.fixedUpdateManagers.AddLast(fu);
                }
                Instance.managersDictionary.Add(type,name,res);
                Instance.allManagers.AddLast(res);
            }
            return res as T;
        }
        public static T RegisterManager<T,P1,P2,P3>(P1 p1,P2 p2,P3 p3,string name = "") where T :class,IManager<P1,P2,P3>
        {
            var type = TypeInfo<T>.Type;
            if (!Instance.managersDictionary.TryGetValue(type, name, out var res))
            {
                res = Activator.CreateInstance(type) as T;
                (res as T).Init(p1, p2, p3);
                if (res is IUpdate u)
                {
                    Instance.updateManagers.AddLast(u);
                }
                if (res is ILateUpdate lu)
                {
                    Instance.lateUpdateManagers.AddLast(lu);
                }
                if (res is IFixedUpdate fu)
                {
                    Instance.fixedUpdateManagers.AddLast(fu);
                }
                Instance.managersDictionary.Add(type,name,res);
                Instance.allManagers.AddLast(res);
            }
            return res as T;
        }

        public static void RemoveManager<T>(string name = "")
        {
            var type = TypeInfo<T>.Type;
            if (Instance.managersDictionary.TryGetValue(type, name, out var res))
            {
                if (res is IUpdate u)
                {
                    Instance.updateManagers.Remove(u);
                }
                if (res is ILateUpdate lu)
                {
                    Instance.lateUpdateManagers.Remove(lu);
                }
                if (res is IFixedUpdate fu)
                {
                    Instance.fixedUpdateManagers.Remove(fu);
                }
                Instance.managersDictionary.Remove(type,name);
                Instance.allManagers.Remove(res);
                (res as IManagerDestroy)?.Destroy();
            }
        }

        public static void Clear()
        {
            // 逆序销毁：后注册的上层 manager 先释放，避免依赖已销毁的底层 manager（如 UIManager 依赖 Messager）。
            // 先拷贝快照，避免 Destroy 内部调用 RemoveManager 修改链表导致遍历失效。
            var snapshot = new List<object>(Instance.allManagers);
            for (int i = snapshot.Count - 1; i >= 0; i--)
            {
                (snapshot[i] as IManagerDestroy)?.Destroy();
            }
            Instance.allManagers.Clear();
            Instance.managersDictionary.Clear();
            Instance.updateManagers.Clear();
            Instance.lateUpdateManagers.Clear();
            Instance.fixedUpdateManagers.Clear();
        }
        public static void Update()
        {
            for (var node = Instance.updateManagers.First; node !=null; node=node.Next)
            {
                node.Value.Update();
            }
            int count = UnityLifeTimeHelper.NextUpdateFinishTask.Count;
            while (count-- > 0)
            {
                ETTask task = UnityLifeTimeHelper.NextUpdateFinishTask.Dequeue();
                task.SetResult();
            }
            count = UnityLifeTimeHelper.UpdateFinishTask.Count;
            while (count-- > 0)
            {
                ETTask task = UnityLifeTimeHelper.UpdateFinishTask.Dequeue();
                task.SetResult();
            }
        }
        public static void LateUpdate()
        {
            for (var node = Instance.lateUpdateManagers.First; node !=null; node=node.Next)
            {
                node.Value.LateUpdate();
            }
            int count = UnityLifeTimeHelper.LateUpdateFinishTask.Count;
            while (count-- > 0)
            {
                ETTask task = UnityLifeTimeHelper.LateUpdateFinishTask.Dequeue();
                task.SetResult();
            }
        }
        
        public static void FixedUpdate()
        {
            for (var node = Instance.fixedUpdateManagers.First; node !=null; node=node.Next)
            {
                node.Value.FixedUpdate();
            }
            int count = UnityLifeTimeHelper.FixedUpdateFinishTask.Count;
            while (count-- > 0)
            {
                ETTask task = UnityLifeTimeHelper.FixedUpdateFinishTask.Dequeue();
                task.SetResult();
            }
        }
    }
}
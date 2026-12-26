using System;
using System.Collections.Generic;
using System.Collections;
using System.Threading;
using HarmonyLib;
using HowToFishTrainer.Runtime;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AbyssalCrab.Runtime
{
    // Only observes native, host-confirmed creature damage. Never modifies HP, input,
    // weapon parameters, damage arguments, return values or the original method flow.
    public static class CombatFeedbackRuntime
    {
        private static TrainerBridgeHost _owner;
        private static Harmony _harmony;
        private static Player _player;
        private static int _scene;
        private static AccessTools.FieldRef<TrainerBridgeHost,float> _lastCommand;
        private static int _mainThread;
        private static volatile bool _cleanupRequested;

        private static GullChallengeRound Round;
        public static GullChallengeRound RoundFor(TrainerBridgeHost host) => host == _owner ? Round : null;
        private static Harmony _gunHooks;
        private static AccessTools.FieldRef<ProjectileManager,uint> _nextProjectile;

        private static void Observe(TrainerBridgeHost host)
        {
            var local = Player.LocalPlayer;
            if (!local || !local.IsServerInitialized)
                throw new InvalidOperationException("需要单人或房主世界的实际伤害结算。");
            if (_owner != host || _player != local || _cleanupRequested) Reset(null);
            if (_harmony != null) return;
            _owner = host; _player = local; _scene = SceneManager.GetActiveScene().handle.GetHashCode();
            _mainThread = Thread.CurrentThread.ManagedThreadId;
            try
            {
                _lastCommand = AccessTools.FieldRefAccess<TrainerBridgeHost,float>("_lastCommandAt");
                var hit = AccessTools.Method(typeof(Creature), "LocalHit");
                var server = AccessTools.Method(typeof(Server), "RpcLogic___HitCreature___215526726");
                if (hit == null || server == null) throw new MissingMethodException("当前游戏伤害接口不匹配");
                _harmony = new Harmony("AbyssalCrab.CombatFeedback." + Guid.NewGuid().ToString("N"));
                _harmony.Patch(hit, new HarmonyMethod(typeof(CombatFeedbackRuntime), "LocalPrefix"));
                _harmony.Patch(server, new HarmonyMethod(typeof(CombatFeedbackRuntime), "DamagePrefix"), new HarmonyMethod(typeof(CombatFeedbackRuntime), "DamagePostfix"));
            }
            catch { Reset(null); throw; }
        }

        public static GullChallengeRound PrepareRound(TrainerBridgeHost host, string id)
        {
            var player = Player.LocalPlayer;
            var weapon = player && player.Holding && player.Holding.HeldItem ? player.Holding.HeldItem.Weapon : null;
            if (!weapon || weapon.UsesArrows || !player.Dying || player.Dying.IsDead || IslandManager.IsLoading)
                throw new InvalidOperationException("请进入测试世界并手持枪械。");
            Observe(host);
            if (Round != null && Round.Reason == null) throw new InvalidOperationException("请先结束当前飞靶挑战。");
            if (_gunHooks == null)
            {
                try
                {
                    _nextProjectile = AccessTools.FieldRefAccess<ProjectileManager,uint>("_nextId");
                    _gunHooks = new Harmony("AbyssalCrab.GullChallenge." + Guid.NewGuid().ToString("N"));
                    _gunHooks.Patch(AccessTools.Method(typeof(Weapon),"Shoot"), new HarmonyMethod(typeof(CombatFeedbackRuntime), "ShotPrefix"), null, null, new HarmonyMethod(typeof(CombatFeedbackRuntime), "ShotFinalizer"));
                    _gunHooks.Patch(AccessTools.Method(typeof(ProjectileManager),"Hit"), new HarmonyMethod(typeof(CombatFeedbackRuntime), "ImpactPrefix"), null, null, new HarmonyMethod(typeof(CombatFeedbackRuntime), "ImpactFinalizer"));
                }
                catch { ReleaseIdleHooks(); throw; }
            }
            Round = new GullChallengeRound(id,weapon);
            return Round;
        }

        public static void ShotPrefix(Weapon __instance, out uint? __state)
        {
            __state = null;
            if (Round == null || !Round.Active || __instance != Round.Gun || __instance.Holder != _player || !ProjectileManager.Instance) return;
            Round.LaunchManager = ProjectileManager.Instance;
            __state = _nextProjectile(Round.LaunchManager); Round.Shooting = true;
        }

        public static void ShotFinalizer(uint? __state,int ____projectileCountPerShot)
        {
            if (!__state.HasValue || Round == null) return;
            Round.Shooting = false;
            var manager = Round.LaunchManager; Round.LaunchManager = null;
            if (!Round.Active || !manager || manager != ProjectileManager.Instance) return;
            Round.RememberVolley(__state.Value,_nextProjectile(manager),____projectileCountPerShot);
        }

        public static void ImpactPrefix(Projectile __0, out bool __state)
        {
            __state = Round != null && Round.Active && __0 != null && __0.IsLocal && __0.Owner == _player &&
                !__0.FromNpc && !__0.IsArrow && Round.Projectiles.Remove(__0.Id);
            if (__state) Round.Impact = true;
        }
        public static void ImpactFinalizer(bool __state) { if (__state && Round != null) Round.Impact = false; }

        public static void LocalPrefix(Creature __instance, Vector3 point, Player player, bool rangedHit, bool fromNpc)
        {
            if (_cleanupRequested || fromNpc || player != _player || player != Player.LocalPlayer || !__instance || __instance.IsDead) return;
            if (Round != null && Round.Active && Round.Birds.ContainsKey(__instance.GetInstanceID()))
                Round.PendingHits.Track(__instance.GetInstanceID(),point.x,point.y,point.z,Time.unscaledTime,
                    rangedHit && (Round.Shooting || Round.Impact));
        }
        public static void DamagePrefix(Creature __0, Player __1, out int __state)
        {
            __state = -1;
            if (!_cleanupRequested && Round != null && Round.Active && __0 && !__0.IsDeinitializing && __0.IsServerInitialized && __1 == _player && _player == Player.LocalPlayer)
                __state = __0.Hp;
        }
        public static void DamagePostfix(Creature __0, Vector3 __3, int __state)
        {
            if (_cleanupRequested || __state <= 0 || !__0) return;
            try
            {
                int damage = Math.Max(0, __state - Math.Max(0, __0.Hp));
                float now = Time.unscaledTime;
                if (Round != null && Round.Active && Round.Birds.ContainsKey(__0.GetInstanceID()) &&
                    Round.PendingHits.Consume(__0.GetInstanceID(),__3.x,__3.y,__3.z,now) && damage > 0)
                    Round.Record(__0.GetInstanceID(),Time.realtimeSinceStartup,__0.Hp <= 0);
            }
            catch
            {
                // A disappearing challenge target must never interrupt native damage handling.
                _cleanupRequested = true;
            }
        }

        public static void Tick(TrainerBridgeHost host)
        {
            if(_cleanupRequested&&host==_owner){Reset(host);return;}
            if (host != _owner || _owner == null || _harmony == null) return;
            try
            {
                if (!SameWorld(host))
                { Reset(host); return; }
                if (Round != null && Round.Active) Round.Tick(_player,Time.realtimeSinceStartup);
                ReleaseIdleHooks();
            }
            catch { Reset(host); }
        }
        private static bool SameWorld(TrainerBridgeHost host)
        {
            return _player && _player == Player.LocalPlayer && _player.IsServerInitialized &&
                SceneManager.GetActiveScene().handle.GetHashCode() == _scene && Time.realtimeSinceStartup - _lastCommand(host) <= 5;
        }
        public static JToken Describe(JToken session)
        {
            var root = session as JObject; if (root == null) return session;
            if (_owner != null && _harmony == null && !SameWorld(_owner)) Reset(_owner);
            root["gullChallenge"] = Round == null || Round.Pending ? null : Round.Snapshot();
            return session;
        }
        public static void RequestReset(TrainerBridgeHost host)
        {
            if(_owner==null||host!=_owner)return;
            if(Thread.CurrentThread.ManagedThreadId==_mainThread){Reset(host);return;}
            _cleanupRequested=true;
        }
        public static void Reset(TrainerBridgeHost host)
        {
            if (host != null && _owner != null && host != _owner) return;
            Round = null; _cleanupRequested = false; _player = null; _owner = null;
            ReleaseIdleHooks();
        }
        private static void ReleaseIdleHooks()
        {
            if (Round != null && Round.Reason == null) return;
            if (_gunHooks != null) { _gunHooks.UnpatchAll(_gunHooks.Id); _gunHooks = null; }
            if (_harmony != null) { _harmony.UnpatchAll(_harmony.Id); _harmony = null; }
        }
    }
    // Registration supplies the exact wave objects, regardless of other birds in the scene.
    public sealed class GullChallengeRound
    {
        public readonly string Id;
        public Weapon Gun;
        public readonly Dictionary<int,Creature> Birds = new Dictionary<int,Creature>();
        public ProjectileManager LaunchManager;
        public readonly HashSet<uint> Projectiles = new HashSet<uint>();
        public readonly CombatHitContext PendingHits = new CombatHitContext();
        public bool Shooting, Impact;
        public string WaveId, Reason;
        public int Total, Hits, Kills;
        public float Started = -1, FirstHit = -1;
        public bool Pending => Started < 0 && Reason == null;
        public bool Active => Started >= 0 && Reason == null;

        public GullChallengeRound(string id,Weapon gun) { Id=id; Gun=gun; }
        public void Bind(IList registered,float now)
        {
            foreach (var entry in registered)
            {
                var item = entry as Item;
                var bird = item ? item.GetComponent<Bird>() : null;
                if (bird) Birds[bird.GetInstanceID()] = bird;
            }
            Total = Birds.Count;
            if (Total == 0 || Total != registered.Count)
                { Finish("游戏未登记完整的飞靶，未开始计分"); return; }
            Started = now;
        }
        public void RememberVolley(uint first,uint end,int pellets)
        {
            if (pellets <= 0 || unchecked(end-first) != (uint)pellets) return;
            for (int i = 0; i < pellets; i++) Projectiles.Add(unchecked(first+(uint)i));
        }
        public void Record(int target,float now,bool killed)
        {
            if (!Active || !(now >= Started && now - Started < 60) || !Birds.ContainsKey(target)) return;
            if (Hits == 0) FirstHit = now - Started;
            Hits++; if (killed) { Kills++; Birds.Remove(target); }
        }
        public void Tick(Player player,float now)
        {
            if (now - Started >= 60) { Finish("60 秒已到"); return; }
            if (IslandManager.IsLoading || !player.Dying || player.Dying.IsDead)
                { Finish("角色或世界状态已改变"); return; }
            var held = player.Holding ? player.Holding.HeldItem : null;
            if (!held || !Gun || held.Weapon != Gun) { Finish("已切换手持武器"); return; }
            foreach (var bird in Birds.Values) if (GameplayTargeting.IsAliveCreature(bird)) return;
            Finish("本轮飞靶均已击落或离场");
        }
        public void Finish(string reason)
        {
            Reason = reason;
            Gun = null; LaunchManager = null; Shooting = Impact = false; Birds.Clear(); Projectiles.Clear();
        }
        public JObject Snapshot()
        {
            return new JObject { ["roundId"] = Id, ["active"] = Active, ["total"] = Total,
                ["hits"] = Hits, ["kills"] = Kills, ["firstHitSeconds"] = FirstHit < 0 ? JValue.CreateNull() : new JValue(FirstHit),
                ["reason"] = Reason ?? "挑战进行中" };
        }
    }
}

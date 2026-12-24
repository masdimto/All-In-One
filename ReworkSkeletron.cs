using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.Localization;
using TerrariaApi.Server;
using TShockAPI;

namespace ReworkSkeletron
{
    [ApiVersion(2, 1)]
    public class ReworkSkeletron : TerrariaPlugin
    {
        public override string Name => "ReworkSkeletron";
        public override Version Version => new Version(2, 1, 0);
        public override string Author => "Custom";
        public override string Description => "Skeletron rework with Skeletron Arena, Golf Clap, Spin Hands, Ritual, and Phase 3.";

        public ReworkSkeletron(Main game) : base(game) { }

        private const int SyncIntervalTicks = 2;
        private const float ArenaHalfWidth = 300f;
        private const float ArenaHalfHeight = 190f;

        private enum BossState
        {
            Phase1_SoloHead,
            Transition_Awakening,
            Phase2_Normal,
            Phase2_Arena,
            Phase2_GolfClap,
            Ritual_Revive,
            Phase3_Normal,
            Phase3_FakeOutDash,
            Phase3_SneezeBarrage
        }

        private int _headIndex = -1;
        private BossState _state = BossState.Phase1_SoloHead;
        private int _stateTimer = 0;
        private bool _hasAwakened = false;
        private bool _hasRevivedHand = false;
        private bool _wasSpinning = false;

        private int _phase2Cooldown = 240;
        private int _phase3Cooldown = 240;

        private Vector2 _anchorPos = Vector2.Zero;
        private Vector2 _arenaCenter = Vector2.Zero;
        private int _targetPlayerIndex = -1;

        private readonly Random _rand = new Random();

        public override void Initialize()
        {
            ServerApi.Hooks.GameUpdate.Register(this, OnGameUpdate);
            ServerApi.Hooks.NpcKilled.Register(this, OnNpcKilled);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ServerApi.Hooks.GameUpdate.Deregister(this, OnGameUpdate);
                ServerApi.Hooks.NpcKilled.Deregister(this, OnNpcKilled);
            }
            base.Dispose(disposing);
        }

        private void OnNpcKilled(NpcKilledEventArgs args)
        {
            if (args.npc.whoAmI == _headIndex)
                ResetBossState();
        }

        private void ResetBossState()
        {
            _headIndex = -1;
            _state = BossState.Phase1_SoloHead;
            _stateTimer = 0;
            _hasAwakened = false;
            _hasRevivedHand = false;
            _wasSpinning = false;
            _phase2Cooldown = 240;
            _phase3Cooldown = 240;
        }

        private void OnGameUpdate(EventArgs args)
        {
            if (_headIndex == -1 || !Main.npc[_headIndex].active || Main.npc[_headIndex].type != NPCID.SkeletronHead)
            {
                for (int i = 0; i < Main.maxNPCs; i++)
                {
                    if (Main.npc[i].active && Main.npc[i].type == NPCID.SkeletronHead)
                    {
                        _headIndex = i;
                        _state = BossState.Phase1_SoloHead;
                        _hasAwakened = false;
                        _hasRevivedHand = false;
                        _wasSpinning = false;
                        _stateTimer = 0;
                        break;
                    }
                }
                if (_headIndex == -1) return;
            }

            NPC head = Main.npc[_headIndex];
            List<NPC> hands = GetActiveHands(_headIndex);

            if (_phase2Cooldown > 0) _phase2Cooldown--;
            if (_phase3Cooldown > 0) _phase3Cooldown--;

            // Transisi HP 80%: Doodle Awakening
            if (!_hasAwakened && _state == BossState.Phase1_SoloHead && head.life <= head.lifeMax * 0.8f)
            {
                _hasAwakened = true;
                _state = BossState.Transition_Awakening;
                _stateTimer = 0;
                _anchorPos = head.Center;
                head.dontTakeDamage = true;
                head.aiStyle = -1;
                head.ai[0] = 0f;
                head.ai[1] = 0f;
                head.ai[2] = 0f;
                head.rotation = 0f;
                head.velocity = Vector2.Zero;
                EnforceHandCount(head, 2);
            }

            // Transisi Ritual (1x saat tangan sisa 1)
            if (_hasAwakened && !_hasRevivedHand && hands.Count == 1 &&
                _state != BossState.Transition_Awakening && _state != BossState.Ritual_Revive)
            {
                _hasRevivedHand = true;
                _wasSpinning = false;
                _state = BossState.Ritual_Revive;
                _stateTimer = 0;
                _anchorPos = head.Center;
                head.dontTakeDamage = true;
                head.aiStyle = -1;
                head.velocity = Vector2.Zero;
                hands[0].aiStyle = -1;
                SendCombatText(head.Center, "NO... NOT YET!", Color.MediumPurple);
            }

            // Transisi Fase 3 (kedua tangan hancur setelah revive)
            if (_hasAwakened && _hasRevivedHand && hands.Count == 0 &&
                _state != BossState.Phase3_Normal &&
                _state != BossState.Phase3_FakeOutDash &&
                _state != BossState.Phase3_SneezeBarrage)
            {
                _wasSpinning = false;
                _state = BossState.Phase3_Normal;
                _stateTimer = 0;
                _phase3Cooldown = 240;
                head.dontTakeDamage = false;
                head.aiStyle = 11;
            }

            switch (_state)
            {
                case BossState.Phase1_SoloHead: HandlePhase1SoloHead(head, hands); break;
                case BossState.Transition_Awakening: HandleDoodleAwakening(head, hands); break;
                case BossState.Phase2_Normal: HandlePhase2Normal(head, hands); break;
                case BossState.Phase2_Arena: HandleSkeletronArena(head, hands); break;
                case BossState.Phase2_GolfClap: HandleGolfClap(head, hands); break;
                case BossState.Ritual_Revive: HandleRitualRevive(head, hands); break;
                case BossState.Phase3_Normal: HandlePhase3Normal(head); break;
                case BossState.Phase3_FakeOutDash: HandleFakeOutDash(head); break;
                case BossState.Phase3_SneezeBarrage: HandleSneezeBarrage(head); break;
            }
        }

        private void RestoreVanillaAI(NPC head, List<NPC> hands)
        {
            head.dontTakeDamage = false;
            head.aiStyle = 11;
            head.rotation = 0f;
            for (int i = 0; i < hands.Count; i++)
            {
                hands[i].dontTakeDamage = false;
                hands[i].aiStyle = 12;
                hands[i].ai[0] = (i % 2 == 0) ? -1f : 1f;
                hands[i].ai[1] = head.whoAmI;
            }
        }

        private void HandlePhase1SoloHead(NPC head, List<NPC> hands)
        {
            foreach (var hand in hands)
            {
                hand.aiStyle = -1;
                hand.dontTakeDamage = true;
                hand.Center = head.Center + new Vector2(0, -1400f);
                hand.velocity = Vector2.Zero;
                SyncNPC(hand.whoAmI);
            }
        }

        private void HandleDoodleAwakening(NPC head, List<NPC> hands)
        {
            _stateTimer++;
            head.aiStyle = -1;
            head.ai[0] = 0f;
            head.ai[1] = 0f;
            head.ai[2] = 0f;
            head.rotation = 0f;
            head.velocity = Vector2.Zero;

            if (_stateTimer < 126)
            {
                foreach (var hand in hands)
                {
                    hand.aiStyle = -1;
                    hand.dontTakeDamage = true;
                    hand.Center = head.Center + new Vector2(0, -1400f);
                    hand.velocity = Vector2.Zero;
                    SyncNPC(hand.whoAmI);
                }
            }

            if (_stateTimer <= 30)
            {
                head.Center = _anchorPos;
            }
            else if (_stateTimer <= 102)
            {
                float progress = (_stateTimer - 30) / 72f;
                float radius = MathHelper.Lerp(140f, 0f, progress);
                float angle = progress * MathHelper.TwoPi * 2.5f;
                Vector2 targetPos = _anchorPos + new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle)) * radius;
                head.velocity = (targetPos - head.Center) * 0.65f;
            }
            else if (_stateTimer <= 126)
            {
                head.velocity = (_anchorPos - head.Center) * 0.5f;
            }
            else if (_stateTimer <= 190)
            {
                float waveProgress = (_stateTimer - 126) / 64f;
                float hopY = waveProgress < 0.3f ? -(float)Math.Sin(waveProgress / 0.3f * MathHelper.Pi) * 65f : 0f;
                Vector2 targetHeadPos = _anchorPos + new Vector2(0, hopY);
                head.velocity = (targetHeadPos - head.Center) * 0.5f;

                for (int i = 0; i < hands.Count; i++)
                {
                    NPC hand = hands[i];
                    hand.aiStyle = -1;
                    hand.dontTakeDamage = false;
                    float side = (i % 2 == 0) ? -1f : 1f;
                    float waveY = (float)Math.Sin(waveProgress * MathHelper.TwoPi * 3f) * 35f;
                    Vector2 desiredHandPos = head.Center + new Vector2(side * 165f, -30f + waveY);
                    hand.velocity = (desiredHandPos - hand.Center) * 0.4f;
                    SyncNPC(hand.whoAmI);
                }
            }
            else
            {
                head.ai[0] = 0f;
                head.ai[1] = 0f;
                head.ai[2] = 0f;
                head.rotation = 0f;
                EnforceHandCount(head, 2);
                RestoreVanillaAI(head, GetActiveHands(_headIndex));
                _state = BossState.Phase2_Normal;
                _stateTimer = 0;
                _phase2Cooldown = 240;
            }

            SyncNPC(head.whoAmI);
        }
        private void HandlePhase2Normal(NPC head, List<NPC> hands)
        {
            // 1. Jika kepala sedang spin (head.ai[1] == 1f) & 2 tangan masih ada -> tangan ikut memutar lurus!
            if (hands.Count >= 2 && head.ai[1] == 1f)
            {
                _wasSpinning = true;
                float radius = 175f;
                float spinSpeed = 0.14f;
                float angle = Main.GameUpdateCount * spinSpeed;

                for (int i = 0; i < 2; i++)
                {
                    NPC hand = hands[i];
                    hand.aiStyle = -1;
                    float handAngle = angle + (i * MathHelper.Pi);
                    Vector2 offset = new Vector2((float)Math.Cos(handAngle), (float)Math.Sin(handAngle)) * radius;
                    Vector2 desiredPos = head.Center + offset;

                    hand.velocity = (desiredPos - hand.Center) * 0.55f;
                    hand.rotation = handAngle;
                    SyncNPC(hand.whoAmI);
                }
                return;
            }

            // 2. Begitu kepala selesai spin, langsung kembalikan tangan ke AI vanilla
            if (_wasSpinning)
            {
                _wasSpinning = false;
                RestoreVanillaAI(head, hands);
            }

            // 3. Logika pemicu Skeletron Arena (tetap jalan saat tidak sedang spin)
            if (hands.Count < 2 || _phase2Cooldown > 0) return;

            int targetIdx = GetClosestPlayerIndex(head.Center);
            if (targetIdx == -1) return;

            _targetPlayerIndex = targetIdx;
            _arenaCenter = Main.player[targetIdx].Center;
            _state = BossState.Phase2_Arena;
            _stateTimer = 0;

            head.dontTakeDamage = true;
            head.aiStyle = -1;
            head.velocity = Vector2.Zero;
            hands[0].dontTakeDamage = true;
            hands[1].dontTakeDamage = true;
            hands[0].aiStyle = -1;
            hands[1].aiStyle = -1;

            SendCombatText(head.Center, "WELCOME TO MY ARENA!", Color.Orange);
            SyncNPC(head.whoAmI, true);
        }

        // Skeletron Arena: Tarik pemain ke kotak -> hujan tulang non-homing lurus ke bawah -> lanjut Golf Clap
        private void HandleSkeletronArena(NPC head, List<NPC> hands)
        {
            if (hands.Count < 2)
            {
                RestoreVanillaAI(head, hands);
                _state = BossState.Phase2_Normal;
                _phase2Cooldown = 360;
                return;
            }

            _stateTimer++;

            Vector2 headSpot = _arenaCenter + new Vector2(0f, -ArenaHalfHeight - 95f);
            Vector2 leftCorner = _arenaCenter + new Vector2(-ArenaHalfWidth, -ArenaHalfHeight);
            Vector2 rightCorner = _arenaCenter + new Vector2(ArenaHalfWidth, -ArenaHalfHeight);

            head.aiStyle = -1;
            head.velocity = (headSpot - head.Center) * 0.35f;
            head.rotation = 0f;

            hands[0].aiStyle = -1;
            hands[1].aiStyle = -1;
            hands[0].velocity = (leftCorner - hands[0].Center) * 0.35f;
            hands[1].velocity = (rightCorner - hands[1].Center) * 0.35f;

            if (_stateTimer == 1)
            {
                for (int i = 0; i < Main.maxPlayers; i++)
                {
                    if (!IsValidPlayer(i)) continue;
                    Player p = Main.player[i];
                    p.Teleport(_arenaCenter, 1);
                    NetMessage.SendData((int)PacketTypes.Teleport, -1, -1, null, 0, i, _arenaCenter.X, _arenaCenter.Y, 1);
                }
            }

            float minX = _arenaCenter.X - ArenaHalfWidth + 18f;
            float maxX = _arenaCenter.X + ArenaHalfWidth - 18f;
            float minY = _arenaCenter.Y - ArenaHalfHeight + 24f;
            float maxY = _arenaCenter.Y + ArenaHalfHeight - 24f;

            for (int i = 0; i < Main.maxPlayers; i++)
            {
                if (!IsValidPlayer(i)) continue;
                Player p = Main.player[i];
                float clampedX = MathHelper.Clamp(p.Center.X, minX, maxX);
                float clampedY = MathHelper.Clamp(p.Center.Y, minY, maxY);

                if (p.Center.X < minX || p.Center.X > maxX || p.Center.Y < minY || p.Center.Y > maxY)
                {
                    p.Teleport(new Vector2(clampedX, clampedY), 1);
                    NetMessage.SendData((int)PacketTypes.Teleport, -1, -1, null, 0, i, clampedX, clampedY, 1);
                }
            }

            if (_stateTimer >= 45 && _stateTimer <= 315 && (_stateTimer - 45) % 18 == 0)
            {
                int dropCount = 3;
                float gapIndex = _rand.Next(dropCount + 1);
                for (int d = 0; d < dropCount; d++)
                {
                    float xPos = _arenaCenter.X - ArenaHalfWidth + 55f + (float)_rand.NextDouble() * (ArenaHalfWidth * 2f - 110f);
                    if (Math.Abs(d - gapIndex) < 0.1f) continue;

                    Vector2 spawnPos = new Vector2(xPos, _arenaCenter.Y - ArenaHalfHeight - 10f);
                    Vector2 vel = new Vector2(0f, 6.8f); // Lurus ke bawah, 100% non-homing
                    int projIdx = Projectile.NewProjectile(null, spawnPos, vel, ProjectileID.SkeletonBone, 18, 1f, Main.myPlayer);
                    if (projIdx >= 0 && projIdx < Main.maxProjectiles)
                    {
                        Projectile proj = Main.projectile[projIdx];
                        proj.hostile = true;
                        proj.friendly = false;
                        proj.aiStyle = 0;
                        NetMessage.SendData((int)PacketTypes.ProjectileNew, -1, -1, null, projIdx);
                    }
                }
            }

            if (_stateTimer >= 340)
            {
                _state = BossState.Phase2_GolfClap;
                _stateTimer = 0;
                head.dontTakeDamage = false;
                hands[0].dontTakeDamage = false;
                hands[1].dontTakeDamage = false;
                SendCombatText(head.Center, "NOT BAD...", Color.LightGoldenrodYellow);
                SyncNPC(head.whoAmI, true);
            }

            SyncNPC(head.whoAmI);
            SyncNPC(hands[0].whoAmI);
            SyncNPC(hands[1].whoAmI);
        }

        // Animasi penutup setelah arena: tepuk tangan pelan 3x mengejek
        private void HandleGolfClap(NPC head, List<NPC> hands)
        {
            if (hands.Count < 2)
            {
                RestoreVanillaAI(head, hands);
                _state = BossState.Phase2_Normal;
                _phase2Cooldown = 360;
                return;
            }

            _stateTimer++;
            head.aiStyle = -1;
            head.velocity = Vector2.Zero;
            head.rotation = 0f;

            NPC leftHand = hands[0];
            NPC rightHand = hands[1];
            leftHand.aiStyle = -1;
            rightHand.aiStyle = -1;

            Vector2 clapCenter = head.Center + new Vector2(0f, 95f);

            if (_stateTimer <= 20)
            {
                Vector2 desiredL = clapCenter + new Vector2(-75f, 0f);
                Vector2 desiredR = clapCenter + new Vector2(75f, 0f);
                leftHand.velocity = (desiredL - leftHand.Center) * 0.35f;
                rightHand.velocity = (desiredR - rightHand.Center) * 0.35f;
            }
            else if (_stateTimer <= 80)
            {
                float clapWave = (float)Math.Abs(Math.Sin((_stateTimer - 20) * MathHelper.Pi / 20f));
                float offsetX = MathHelper.Lerp(28f, 75f, clapWave);

                Vector2 desiredL = clapCenter + new Vector2(-offsetX, 0f);
                Vector2 desiredR = clapCenter + new Vector2(offsetX, 0f);
                leftHand.velocity = (desiredL - leftHand.Center) * 0.45f;
                rightHand.velocity = (desiredR - rightHand.Center) * 0.45f;

                if (_stateTimer == 40 || _stateTimer == 60 || _stateTimer == 80)
                {
                    SendCombatText(clapCenter, "CLAP!", Color.White);
                }
            }
            else if (_stateTimer >= 95)
            {
                RestoreVanillaAI(head, hands);
                _state = BossState.Phase2_Normal;
                _stateTimer = 0;
            }

            SyncNPC(head.whoAmI);
            SyncNPC(leftHand.whoAmI);
            SyncNPC(rightHand.whoAmI);
        }

        private void HandleRitualRevive(NPC head, List<NPC> hands)
        {
            _stateTimer++;
            head.aiStyle = -1;
            head.velocity = Vector2.Zero;
            head.Center = _anchorPos;

            if (hands.Count >= 1)
            {
                NPC hand = hands[0];
                hand.aiStyle = -1;
                float angle = _stateTimer * 0.22f;
                Vector2 desiredPos = head.Center + new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle)) * 155f;
                hand.velocity = (desiredPos - hand.Center) * 0.45f;
                SyncNPC(hand.whoAmI);
            }

            if (_stateTimer == 150)
            {
                SendCombatText(head.Center, "AWAKEN!", Color.Violet);

                EnforceHandCount(head, 2);
                List<NPC> updatedHands = GetActiveHands(_headIndex);
                foreach (var h in updatedHands)
                {
                    if (h.life > h.lifeMax / 2)
                        h.life = h.lifeMax / 2;
                }

                SpawnDungeonMinion(head.Center + new Vector2(-180, -40), NPCID.AngryBones);
                SpawnDungeonMinion(head.Center + new Vector2(180, -40), NPCID.DarkCaster);
                SpawnDungeonMinion(head.Center + new Vector2(0, -160), NPCID.CursedSkull);

                RestoreVanillaAI(head, updatedHands);
                _state = BossState.Phase2_Normal;
                _stateTimer = 0;
                _phase2Cooldown = 300;
            }

            SyncNPC(head.whoAmI);
        }

        private void HandlePhase3Normal(NPC head)
        {
            if (_phase3Cooldown > 0 || head.ai[1] == 1f) return;

            int targetIdx = GetClosestPlayerIndex(head.Center);
            if (targetIdx == -1) return;

            _targetPlayerIndex = targetIdx;
            _stateTimer = 0;
            _anchorPos = head.Center;
            head.aiStyle = -1;

            if (_rand.Next(100) < 35)
            {
                _state = BossState.Phase3_FakeOutDash;
                SendCombatText(head.Center, _rand.Next(2) == 0 ? "BOO!" : "GOTCHA!", Color.Crimson);
            }
            else
            {
                _state = BossState.Phase3_SneezeBarrage;
                SendCombatText(head.Center, "AH... AH...", Color.LightGoldenrodYellow);
            }
        }

        private void HandleFakeOutDash(NPC head)
        {
            _stateTimer++;
            head.aiStyle = -1;

            if (!IsValidPlayer(_targetPlayerIndex))
            {
                head.aiStyle = 11;
                _state = BossState.Phase3_Normal;
                _phase3Cooldown = 540;
                return;
            }

            Player target = Main.player[_targetPlayerIndex];
            if (_stateTimer <= 48)
            {
                head.velocity *= 0.85f;
                if (_stateTimer == 48)
                {
                    Vector2 dir = target.Center - head.Center;
                    if (dir != Vector2.Zero) dir.Normalize();
                    head.velocity = dir * 24f;
                    SyncNPC(head.whoAmI, true);
                }
            }
            else if (_stateTimer > 78)
            {
                head.velocity *= 0.4f;
                head.aiStyle = 11;
                _state = BossState.Phase3_Normal;
                _phase3Cooldown = 540;
                SyncNPC(head.whoAmI, true);
            }

            SyncNPC(head.whoAmI);
        }

        private void HandleSneezeBarrage(NPC head)
        {
            _stateTimer++;
            head.aiStyle = -1;

            if (!IsValidPlayer(_targetPlayerIndex))
            {
                head.aiStyle = 11;
                _state = BossState.Phase3_Normal;
                _phase3Cooldown = 360;
                return;
            }

            Player target = Main.player[_targetPlayerIndex];
            if (_stateTimer <= 90)
            {
                head.velocity = Vector2.Zero;
                head.Center = _anchorPos + new Vector2(_rand.Next(-5, 6), _rand.Next(-5, 6));
                SyncNPC(head.whoAmI);
            }
            else if (_stateTimer == 91)
            {
                head.Center = _anchorPos;
                SendCombatText(head.Center, "ACHOO!", Color.White);
                Vector2 dir = target.Center - head.Center;
                if (dir == Vector2.Zero) dir = Vector2.UnitX;
                dir.Normalize();
                head.velocity = -dir * 6f;

                FireBoneFan(head.Center, target.Center, 10, 50f, 11f, 18);
                SyncNPC(head.whoAmI, true);
            }
            else if (_stateTimer >= 120)
            {
                head.aiStyle = 11;
                _state = BossState.Phase3_Normal;
                _phase3Cooldown = 360;
            }
        }

        private void FireBoneFan(Vector2 origin, Vector2 targetPos, int count, float totalSpreadDeg, float speed, int damage)
        {
            Vector2 baseDir = targetPos - origin;
            if (baseDir == Vector2.Zero) baseDir = Vector2.UnitX;
            baseDir.Normalize();

            float startAngle = -totalSpreadDeg / 2f;
            float step = count > 1 ? totalSpreadDeg / (count - 1) : 0f;

            for (int i = 0; i < count; i++)
            {
                float angleRad = MathHelper.ToRadians(startAngle + step * i);
                Vector2 vel = baseDir.RotatedBy(angleRad) * speed;
                int projIdx = Projectile.NewProjectile(null, origin, vel, ProjectileID.SkeletonBone, damage, 2f, Main.myPlayer);
                if (projIdx >= 0 && projIdx < Main.maxProjectiles)
                {
                    Projectile p = Main.projectile[projIdx];
                    p.hostile = true;
                    p.friendly = false;
                    NetMessage.SendData((int)PacketTypes.ProjectileNew, -1, -1, null, projIdx);
                }
            }
        }

        private void EnforceHandCount(NPC head, int desiredCount)
        {
            List<NPC> hands = GetActiveHands(head.whoAmI);

            while (hands.Count > desiredCount)
            {
                NPC extra = hands[hands.Count - 1];
                extra.active = false;
                SyncNPC(extra.whoAmI, true);
                hands.RemoveAt(hands.Count - 1);
            }

            while (hands.Count < desiredCount)
            {
                float side = (hands.Count % 2 == 0) ? -1f : 1f;
                int newHandIdx = NPC.NewNPC(null, (int)head.Center.X + (int)(side * 150f), (int)head.Center.Y, NPCID.SkeletronHand);
                if (newHandIdx >= 0 && newHandIdx < Main.maxNPCs)
                {
                    NPC newHand = Main.npc[newHandIdx];
                    newHand.ai[0] = side;
                    newHand.ai[1] = head.whoAmI;
                    SyncNPC(newHandIdx, true);
                    hands.Add(newHand);
                }
                else break;
            }
        }

        private List<NPC> GetActiveHands(int headIdx)
        {
            List<NPC> list = new List<NPC>();
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC npc = Main.npc[i];
                if (npc.active && npc.type == NPCID.SkeletronHand && (int)npc.ai[1] == headIdx)
                    list.Add(npc);
            }
            return list;
        }

        private int GetClosestPlayerIndex(Vector2 pos)
        {
            int best = -1;
            float bestDist = float.MaxValue;
            for (int i = 0; i < Main.maxPlayers; i++)
            {
                if (!IsValidPlayer(i)) continue;
                float d = Vector2.DistanceSquared(pos, Main.player[i].Center);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = i;
                }
            }
            return best;
        }

        private bool IsValidPlayer(int idx)
        {
            return idx >= 0 && idx < Main.maxPlayers && Main.player[idx] != null && Main.player[idx].active && !Main.player[idx].dead;
        }

        private void SpawnDungeonMinion(Vector2 pos, int npcType)
        {
            int idx = NPC.NewNPC(null, (int)pos.X, (int)pos.Y, npcType);
            if (idx >= 0 && idx < Main.maxNPCs)
                SyncNPC(idx, true);
        }

        private void SyncNPC(int npcIndex, bool force = false)
        {
            if (force || Main.GameUpdateCount % SyncIntervalTicks == 0)
            {
                Main.npc[npcIndex].netUpdate = true;
                NetMessage.SendData((int)PacketTypes.NpcUpdate, -1, -1, null, npcIndex);
            }
        }

        private void SendCombatText(Vector2 pos, string text, Color color)
        {
            NetMessage.SendData((int)PacketTypes.CreateCombatTextExtended, -1, -1,
                NetworkText.FromLiteral(text), (int)color.PackedValue, pos.X, pos.Y - 40f);
        }
    }
}

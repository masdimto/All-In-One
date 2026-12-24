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
        public override Version Version => new Version(1, 2, 0);
        public override string Author => "Custom";
        public override string Description => "Multi-phase expressive Skeletron rework with smooth velocity sync.";

        public ReworkSkeletron(Main game) : base(game) { }

        private const int SyncIntervalTicks = 2; // Sama seperti ReworkQueenBee agar visual & hitbox sinkron

        private enum BossState
        {
            Phase1_SoloHead,
            Transition_Awakening,
            Phase2_Normal,
            Phase2_ClappingSlam,
            Phase2_PincerCage,
            Phase2_HeadToss,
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

        private int _globalCooldown = 180;
        private int _clapCooldown = 0;
        private int _pincerCooldown = 0;
        private int _phase3Cooldown = 240;

        private float _prevHeadAi1 = 0f;
        private bool _useHeadsUpText = false;

        private Vector2 _anchorPos = Vector2.Zero;
        private Vector2 _aimDir = Vector2.UnitX;
        private Vector2 _handAStart = Vector2.Zero;
        private Vector2 _handBStart = Vector2.Zero;
        private Vector2 _handTargetPos = Vector2.Zero;
        private int _targetPlayerIndex = -1;
        private int _tossHandA = -1;
        private int _tossHandB = -1;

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
            _globalCooldown = 180;
            _clapCooldown = 0;
            _pincerCooldown = 0;
            _phase3Cooldown = 240;
            _prevHeadAi1 = 0f;
            _tossHandA = -1;
            _tossHandB = -1;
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
                        _stateTimer = 0;
                        _prevHeadAi1 = Main.npc[i].ai[1];
                        break;
                    }
                }
                if (_headIndex == -1) return;
            }

            NPC head = Main.npc[_headIndex];
            List<NPC> hands = GetActiveHands(_headIndex);

            if (_globalCooldown > 0) _globalCooldown--;
            if (_clapCooldown > 0) _clapCooldown--;
            if (_pincerCooldown > 0) _pincerCooldown--;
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
            }

            // Transisi Ritual (1x saat tangan sisa 1)
            if (_hasAwakened && !_hasRevivedHand && hands.Count == 1 &&
                _state != BossState.Transition_Awakening && _state != BossState.Ritual_Revive)
            {
                _hasRevivedHand = true;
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
                case BossState.Phase2_ClappingSlam: HandleClappingSlam(head, hands); break;
                case BossState.Phase2_PincerCage: HandlePincerCage(head, hands); break;
                case BossState.Phase2_HeadToss: HandleHeadToss(head, hands); break;
                case BossState.Ritual_Revive: HandleRitualRevive(head, hands); break;
                case BossState.Phase3_Normal: HandlePhase3Normal(head); break;
                case BossState.Phase3_FakeOutDash: HandleFakeOutDash(head); break;
                case BossState.Phase3_SneezeBarrage: HandleSneezeBarrage(head); break;
            }
        }

        private void RestoreVanillaAI(NPC head, List<NPC> hands)
        {
            head.aiStyle = 11;
            head.rotation = 0f;
            foreach (var h in hands)
                h.aiStyle = 12;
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
            head.ai[1] = 0f; // Hentikan status spin di client
            head.ai[2] = 0f;
            head.rotation = 0f; // Pastikan tidak ada sisa putaran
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
                head.rotation = 0f;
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
                    float side = (i == 0) ? -1f : 1f;
                    float waveY = (float)Math.Sin(waveProgress * MathHelper.TwoPi * 3f) * 35f;
                    Vector2 desiredHandPos = head.Center + new Vector2(side * 165f, -30f + waveY);
                    hand.velocity = (desiredHandPos - hand.Center) * 0.4f;
                    SyncNPC(hand.whoAmI);
                }
            }
            else
            {
                head.dontTakeDamage = false;
                head.ai[0] = 0f;
                head.ai[1] = 0f;
                head.ai[2] = 0f;
                head.rotation = 0f;
                RestoreVanillaAI(head, hands);
                _state = BossState.Phase2_Normal;
                _stateTimer = 0;
                _globalCooldown = 180;
                _prevHeadAi1 = 0f;
            }

            SyncNPC(head.whoAmI);
        }
        private void HandlePhase2Normal(NPC head, List<NPC> hands)
        {
            if (hands.Count < 2)
            {
                _prevHeadAi1 = head.ai[1];
                return;
            }

            int targetIdx = GetClosestPlayerIndex(head.Center);
            if (targetIdx == -1)
            {
                _prevHeadAi1 = head.ai[1];
                return;
            }

            // Prioritas: Tepat saat kepala mau mulai Spin -> Head Toss (tanpa cooldown)
            if (head.ai[1] == 1f && _prevHeadAi1 != 1f)
            {
                _prevHeadAi1 = 1f;
                _targetPlayerIndex = targetIdx;
                _state = BossState.Phase2_HeadToss;
                _stateTimer = 0;
                _anchorPos = head.Center;

                _tossHandA = hands[0].whoAmI;
                _tossHandB = hands[1].whoAmI;
                _handAStart = hands[0].Center;
                _handTargetPos = FindGroundBelow(hands[0].Center, 600f);

                head.aiStyle = -1;
                hands[0].aiStyle = -1;
                hands[1].aiStyle = -1;

                string text = _useHeadsUpText ? "HEADS UP!" : "CATCH THIS!";
                _useHeadsUpText = !_useHeadsUpText;
                SendCombatText(head.Center, text, Color.Orange);
                return;
            }

            _prevHeadAi1 = head.ai[1];

            if (_globalCooldown > 0) return;

            List<BossState> availableMoves = new List<BossState>();
            if (_clapCooldown <= 0) availableMoves.Add(BossState.Phase2_ClappingSlam);
            if (_pincerCooldown <= 0) availableMoves.Add(BossState.Phase2_PincerCage);
            if (availableMoves.Count == 0) return;

            BossState chosen = availableMoves[_rand.Next(availableMoves.Count)];
            _targetPlayerIndex = targetIdx;
            _state = chosen;
            _stateTimer = 0;
            _anchorPos = head.Center;
            _handAStart = hands[0].Center;
            _handBStart = hands[1].Center;
            hands[0].aiStyle = -1;
            hands[1].aiStyle = -1;
        }

        private void HandleClappingSlam(NPC head, List<NPC> hands)
        {
            if (hands.Count < 2 || !IsValidPlayer(_targetPlayerIndex))
            {
                EndPhase2Move(BossState.Phase2_ClappingSlam, head, hands);
                return;
            }

            _stateTimer++;
            Player target = Main.player[_targetPlayerIndex];
            NPC leftHand = hands[0];
            NPC rightHand = hands[1];
            leftHand.aiStyle = -1;
            rightHand.aiStyle = -1;

            // Tick 1-50: Langsung menuju & terus mengikuti kanan-kiri pemain dengan jarak tetap (320px)
            if (_stateTimer <= 50)
            {
                Vector2 desiredL = target.Center + new Vector2(-320f, 0f);
                Vector2 desiredR = target.Center + new Vector2(320f, 0f);
                leftHand.velocity = (desiredL - leftHand.Center) * 0.38f;
                rightHand.velocity = (desiredR - rightHand.Center) * 0.38f;

                // Kunci posisi pemain tepat di akhir wind-up untuk titik jepit
                if (_stateTimer == 50)
                {
                    _handAStart = leftHand.Center;
                    _handBStart = rightHand.Center;
                    _anchorPos = target.Center;
                }
            }
            // Tick 51-65: Menepuk cepat ke titik jepit terakhir
            else if (_stateTimer <= 65)
            {
                float p = (_stateTimer - 50) / 15f;
                Vector2 desiredL = Vector2.Lerp(_handAStart, _anchorPos + new Vector2(-20f, 0f), p);
                Vector2 desiredR = Vector2.Lerp(_handBStart, _anchorPos + new Vector2(20f, 0f), p);
                leftHand.velocity = (desiredL - leftHand.Center) * 0.65f;
                rightHand.velocity = (desiredR - rightHand.Center) * 0.65f;
            }
            else if (_stateTimer > 85)
            {
                EndPhase2Move(BossState.Phase2_ClappingSlam, head, hands);
                return;
            }

            SyncNPC(leftHand.whoAmI);
            SyncNPC(rightHand.whoAmI);
        }

        private void HandlePincerCage(NPC head, List<NPC> hands)
        {
            if (hands.Count < 2 || !IsValidPlayer(_targetPlayerIndex))
            {
                EndPhase2Move(BossState.Phase2_PincerCage, head, hands);
                return;
            }

            _stateTimer++;
            Player target = Main.player[_targetPlayerIndex];
            NPC topHand = hands[0];
            NPC bottomHand = hands[1];
            topHand.aiStyle = -1;
            bottomHand.aiStyle = -1;

            // Tick 1-50: Langsung menuju & terus mengikuti atas-bawah pemain dengan jarak tetap (300px)
            if (_stateTimer <= 50)
            {
                Vector2 desiredT = target.Center + new Vector2(0f, -300f);
                Vector2 desiredB = target.Center + new Vector2(0f, 300f);
                topHand.velocity = (desiredT - topHand.Center) * 0.38f;
                bottomHand.velocity = (desiredB - bottomHand.Center) * 0.38f;

                // Kunci posisi pemain tepat di akhir wind-up untuk titik jepit
                if (_stateTimer == 50)
                {
                    _handAStart = topHand.Center;
                    _handBStart = bottomHand.Center;
                    _anchorPos = target.Center;
                }
            }
            // Tick 51-65: Menjepit cepat ke titik jepit terakhir
            else if (_stateTimer <= 65)
            {
                float p = (_stateTimer - 50) / 15f;
                Vector2 desiredT = Vector2.Lerp(_handAStart, _anchorPos + new Vector2(0f, -20f), p);
                Vector2 desiredB = Vector2.Lerp(_handBStart, _anchorPos + new Vector2(0f, 20f), p);
                topHand.velocity = (desiredT - topHand.Center) * 0.65f;
                bottomHand.velocity = (desiredB - bottomHand.Center) * 0.65f;
            }
            else if (_stateTimer > 85)
            {
                EndPhase2Move(BossState.Phase2_PincerCage, head, hands);
                return;
            }

            SyncNPC(topHand.whoAmI);
            SyncNPC(bottomHand.whoAmI);
        }

        private void HandleHeadToss(NPC head, List<NPC> hands)
        {
            if (_tossHandA == -1 || _tossHandB == -1 ||
                !Main.npc[_tossHandA].active || !Main.npc[_tossHandB].active ||
                !IsValidPlayer(_targetPlayerIndex))
            {
                EndPhase2Move(BossState.Phase2_HeadToss, head, hands);
                return;
            }

            _stateTimer++;
            head.aiStyle = -1;
            NPC handA = Main.npc[_tossHandA];
            NPC handB = Main.npc[_tossHandB];
            handA.aiStyle = -1;
            handB.aiStyle = -1;
            Player target = Main.player[_targetPlayerIndex];

            handA.velocity = (_handTargetPos - handA.Center) * 0.25f;
            SyncNPC(handA.whoAmI);

            if (_stateTimer <= 36)
            {
                if (_stateTimer <= 27)
                {
                    Vector2 toPlayer = target.Center - _anchorPos;
                    if (toPlayer != Vector2.Zero)
                        _aimDir = Vector2.Normalize(toPlayer);
                }

                float progress = _stateTimer / 36f;
                float pullBackDist = MathHelper.Lerp(0f, 70f, progress);
                Vector2 desiredHeadPos = _anchorPos - (_aimDir * pullBackDist);
                Vector2 desiredHandBPos = desiredHeadPos - (_aimDir * 48f);

                head.velocity = (desiredHeadPos - head.Center) * 0.45f;
                handB.velocity = (desiredHandBPos - handB.Center) * 0.45f;

                if (_stateTimer == 36)
                {
                    _handBStart = head.Center;
                    head.velocity = _aimDir * 22f;
                }

                SyncNPC(head.whoAmI);
                SyncNPC(handB.whoAmI);
            }
            else if (_stateTimer <= 46)
            {
                float p = (_stateTimer - 36) / 10f;
                Vector2 desiredHandBPos = Vector2.Lerp(_handBStart - (_aimDir * 48f), _handBStart + (_aimDir * 85f), p);
                handB.velocity = (desiredHandBPos - handB.Center) * 0.55f;
                head.rotation += 0.45f;
                SyncNPC(head.whoAmI);
                SyncNPC(handB.whoAmI);
            }
            else if (_stateTimer <= 75)
            {
                head.rotation += 0.45f;
                handB.velocity *= 0.85f;
                SyncNPC(handB.whoAmI);
                SyncNPC(head.whoAmI);
            }
            else
            {
                head.velocity *= 0.4f;
                EndPhase2Move(BossState.Phase2_HeadToss, head, hands);
            }
        }

        private void EndPhase2Move(BossState finishedMove, NPC head, List<NPC> hands)
        {
            RestoreVanillaAI(head, hands);
            _state = BossState.Phase2_Normal;
            _stateTimer = 0;

            if (finishedMove == BossState.Phase2_ClappingSlam)
            {
                _clapCooldown = 480;
                _globalCooldown = 240;
            }
            else if (finishedMove == BossState.Phase2_PincerCage)
            {
                _pincerCooldown = 480;
                _globalCooldown = 240;
            }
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

                float newSide = hands.Count >= 1 ? (hands[0].ai[0] < 0f ? 1f : -1f) : -1f;
                int newHandIdx = NPC.NewNPC(null, (int)head.Center.X + (int)(newSide * 150), (int)head.Center.Y, NPCID.SkeletronHand);
                if (newHandIdx >= 0 && newHandIdx < Main.maxNPCs)
                {
                    NPC newHand = Main.npc[newHandIdx];
                    newHand.ai[0] = newSide;
                    newHand.ai[1] = head.whoAmI;
                    newHand.life = newHand.lifeMax / 2;
                    SyncNPC(newHandIdx);
                }

                SpawnDungeonMinion(head.Center + new Vector2(-180, -40), NPCID.AngryBones);
                SpawnDungeonMinion(head.Center + new Vector2(180, -40), NPCID.DarkCaster);
                SpawnDungeonMinion(head.Center + new Vector2(0, -160), NPCID.CursedSkull);

                head.dontTakeDamage = false;
                RestoreVanillaAI(head, GetActiveHands(_headIndex));
                _state = BossState.Phase2_Normal;
                _stateTimer = 0;
                _globalCooldown = 240;
                _prevHeadAi1 = head.ai[1];
            }

            SyncNPC(head.whoAmI);
        }

        private void HandlePhase3Normal(NPC head)
        {
            if (_phase3Cooldown > 0) return;

            // Jangan jalankan animasi spesial (termasuk Bersin) saat kepala sedang rotasi/spin
            if (head.ai[1] == 1f) return;

            int targetIdx = GetClosestPlayerIndex(head.Center);
            if (targetIdx == -1) return;

            _targetPlayerIndex = targetIdx;
            _stateTimer = 0;
            _anchorPos = head.Center;
            head.aiStyle = -1;

            // 35% Fake-Out Dash, 65% Sneeze Barrage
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
                }
            }
            else if (_stateTimer > 78)
            {
                head.velocity *= 0.4f;
                head.aiStyle = 11;
                _state = BossState.Phase3_Normal;
                _phase3Cooldown = 540; // 9 detik cooldown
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

                for (int i = 0; i < 10; i++)
                {
                    float spread = MathHelper.ToRadians((float)(_rand.NextDouble() * 50.0 - 25.0));
                    Vector2 boneVel = dir.RotatedBy(spread) * (float)(8.5 + _rand.NextDouble() * 5.0);
                    int projIdx = Projectile.NewProjectile(null, head.Center, boneVel, ProjectileID.SkeletonBone, 18, 2f, Main.myPlayer);
                    if (projIdx >= 0 && projIdx < Main.maxProjectiles)
                    {
                        Projectile p = Main.projectile[projIdx];
                        p.hostile = true;
                        p.friendly = false;
                        NetMessage.SendData((int)PacketTypes.ProjectileNew, -1, -1, null, projIdx);
                    }
                }
                SyncNPC(head.whoAmI);
            }
            else if (_stateTimer >= 120)
            {
                head.aiStyle = 11;
                _state = BossState.Phase3_Normal;
                _phase3Cooldown = 360; // 6 detik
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

        private Vector2 FindGroundBelow(Vector2 start, float maxDist)
        {
            int startTileX = (int)(start.X / 16f);
            int startTileY = (int)(start.Y / 16f);
            int maxTiles = (int)(maxDist / 16f);

            for (int y = startTileY; y < Math.Min(Main.maxTilesY - 1, startTileY + maxTiles); y++)
            {
                ITile tile = Main.tile[startTileX, y];
                if (tile != null && tile.active() && (Main.tileSolid[tile.type] || Main.tileSolidTop[tile.type]))
                    return new Vector2(start.X, y * 16f - 24f);
            }
            return start + new Vector2(0, 220f);
        }

        private void SpawnDungeonMinion(Vector2 pos, int npcType)
        {
            int idx = NPC.NewNPC(null, (int)pos.X, (int)pos.Y, npcType);
            if (idx >= 0 && idx < Main.maxNPCs)
                SyncNPC(idx);
        }

        private void SyncNPC(int npcIndex)
        {
            if (Main.GameUpdateCount % SyncIntervalTicks == 0)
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

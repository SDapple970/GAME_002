#if UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Game.Combat.Core;
using Game.Combat.Adapters;
using Game.Combat.Data;
using Game.Combat.Effects;
using Game.Combat.Environment;
using Game.Combat.Animation;
using Game.Combat.Model;
using Game.Combat.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Game.Tests.Combat
{
    public sealed class CombatFinalExchangePresentationTests
    {
        private readonly List<GameObject> _createdObjects = new List<GameObject>();

        [UnityTest]
        public IEnumerator ClashOutcome_WaitsForPreparationAndResultBeforeNextDecision()
        {
            yield return new EnterPlayMode();
            yield return RunClashTimingScenario();
            yield return new ExitPlayMode();
        }

        private IEnumerator RunClashTimingScenario()
        {
            Fixture f = CreateFixture(allyPower: 3, enemyPower: 1);
            Assert.That(f.Bind(), Is.True);
            CombatDirector director = CreateActiveDirector();
            float resultHiddenAt = -1f, winningSkillAt = -1f, impactAt = -1f;
            director.ClashComparisonStageChanged += (_, stage) => { if (stage == 2) resultHiddenAt = Time.time; };
            director.FinalPresentationCueRaised += cue =>
            {
                if (cue.Kind == CombatFinalPresentationCueKind.WinningSkill) winningSkillAt = Time.time;
                if (cue.Kind == CombatFinalPresentationCueKind.OutcomeHold) impactAt = Time.time;
            };
            Assert.That(director.BindFinalExchange(f.Orchestrator, f.Session), Is.True);
            Assert.That(f.SubmitAllyAttack(), Is.True);
            Assert.That(f.Orchestrator.SubmitResponse(new CombatResponseDeclaration(f.Enemy, f.EnemySkill),
                f.Orchestrator.PendingDecisionRequest.ExchangeVersion), Is.True);
            float deadline = Time.realtimeSinceStartup + 10f;
            while (impactAt < 0f && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(impactAt, Is.GreaterThanOrEqualTo(0f));
            Assert.That(winningSkillAt - resultHiddenAt, Is.GreaterThanOrEqualTo(.23f));
            Assert.That(f.StateMachine.Phase, Is.EqualTo(Phase.ApplyOutcome));
            while (f.StateMachine.Phase == Phase.ApplyOutcome && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(f.StateMachine.Phase, Is.EqualTo(Phase.ChainDecision));
            Assert.That(Time.time - impactAt, Is.GreaterThanOrEqualTo(.73f));
            Assert.That(f.Enemy.HP, Is.EqualTo(f.Enemy.MaxHP - 1));
        }

        [UnityTest]
        public IEnumerator HpNumbers_UseReceiptsDeduplicateAndStopOnUnbind()
        {
            yield return new EnterPlayMode();
            Fixture f = CreateFixture();
            Assert.That(f.Bind(), Is.True);
            GameObject canvasObject = new GameObject("CombatCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
            _createdObjects.Add(canvasObject);
            Canvas canvas = canvasObject.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            GameObject cameraObject = NewObject("HpNumbersCamera");
            cameraObject.tag = "MainCamera";
            Camera camera = cameraObject.AddComponent<Camera>();
            camera.transform.position = new Vector3(0f, 0f, -10f);
            GameObject targetObject = NewObject("HpNumbersTarget");
            FieldCombatantAdapter target = new FieldCombatantAdapter(99, Side.Enemies, targetObject, null, 0);
            CombatDirector director = NewObject("HpNumbersDirector").AddComponent<CombatDirector>();
            Assert.That(director.BindFinalExchange(f.Orchestrator, f.Session), Is.True);
            Canvas.ForceUpdateCanvases();
            MethodInfo show = typeof(CombatDirector).GetMethod("ShowHpNumbers", BindingFlags.Instance | BindingFlags.NonPublic);
            var targetResult = new CombatSkillTargetResult(target, 10, 9, 4, 3, 1, true);
            var result = new CombatSkillExecutionResult(f.Ally, f.AllySkill, CombatClashOutcome.AttackerWin,
                new[] { targetResult }, null);
            MethodInfo allOut = typeof(CombatDirector).GetMethod("HandleAllOutPresentationRequested", BindingFlags.Instance | BindingFlags.NonPublic);
            allOut.Invoke(director, new object[] { result });
            Text[] labels = canvasObject.GetComponentsInChildren<Text>();
            Assert.That(labels.Length, Is.EqualTo(2));
            Assert.That(labels[0].text, Is.EqualTo("-4"));
            Assert.That(labels[1].text, Is.EqualTo("+3"));
            Assert.That(labels[0].raycastTarget, Is.False);
            var outcome = new CombatOutcomePresentationRequest(1, 1, null, CombatResponseState.Pending,
                null, null, null, result, null, null, null, null, null, () => true);
            MethodInfo normal = typeof(CombatDirector).GetMethod("PlayFinalTargetResults", BindingFlags.Instance | BindingFlags.NonPublic);
            normal.Invoke(director, new object[] { outcome, f.AllySkill });
            Assert.That(canvasObject.GetComponentsInChildren<Text>().Length, Is.EqualTo(2));
            var unknown = new CombatSkillExecutionResult(f.Ally, f.AllySkill, CombatClashOutcome.AttackerWin,
                new[] { new CombatSkillTargetResult(target, 10, 5) }, null);
            show.Invoke(director, new object[] { unknown });
            Assert.That(canvasObject.GetComponentsInChildren<Text>().Length, Is.EqualTo(2));
            var zero = new CombatSkillExecutionResult(f.Ally, f.AllySkill, CombatClashOutcome.AttackerWin,
                new[] { new CombatSkillTargetResult(target, 10, 10, 0, 0, 1, false) }, null);
            show.Invoke(director, new object[] { zero });
            Assert.That(canvasObject.GetComponentsInChildren<Text>().Length, Is.EqualTo(2));
            targetObject.SetActive(false);
            var repeatedValue = new CombatSkillExecutionResult(f.Ally, f.AllySkill, CombatClashOutcome.AttackerWin,
                new[] { new CombatSkillTargetResult(target, 10, 6, 4, 0, 2, false) }, null);
            show.Invoke(director, new object[] { repeatedValue });
            Assert.That(canvasObject.GetComponentsInChildren<Text>().Length, Is.EqualTo(3));
            GameObject secondObject = NewObject("HpNumbersSecondTarget");
            secondObject.transform.position = Vector3.right;
            FieldCombatantAdapter secondTarget = new FieldCombatantAdapter(100, Side.Enemies, secondObject, null, 0);
            var multipleTargets = new CombatSkillExecutionResult(f.Ally, f.AllySkill, CombatClashOutcome.AttackerWin,
                new[]
                {
                    new CombatSkillTargetResult(target, 10, 6, 4, 0, 2, false),
                    new CombatSkillTargetResult(secondTarget, 10, 8, 2, 0, 1, false)
                }, null);
            show.Invoke(director, new object[] { multipleTargets });
            Text[] allLabels = canvasObject.GetComponentsInChildren<Text>();
            Assert.That(allLabels.Length, Is.EqualTo(5));
            Assert.That(allLabels[4].text, Is.EqualTo("-2"));
            Assert.That(((RectTransform)allLabels[3].transform).anchoredPosition.x,
                Is.Not.EqualTo(((RectTransform)allLabels[4].transform).anchoredPosition.x));
            Time.timeScale = 0f;
            Vector2 pausedPosition = ((RectTransform)labels[0].transform).anchoredPosition;
            yield return null;
            Assert.That(((RectTransform)labels[0].transform).anchoredPosition, Is.EqualTo(pausedPosition));
            Time.timeScale = 1f;
            director.UnbindFinalExchange();
            Assert.That(director.isActiveAndEnabled, Is.True);
            float startTime = Time.time;
            float deadline = Time.realtimeSinceStartup + 5f;
            while (Time.time - startTime < 1.2f && Time.realtimeSinceStartup < deadline)
                yield return null;
            Assert.That(Time.time - startTime, Is.GreaterThanOrEqualTo(0.8f), "게임 시간이 진행되어야 합니다.");
            yield return null;
            Assert.That(canvasObject.GetComponentsInChildren<Text>().Length, Is.Zero);
            yield return new ExitPlayMode();
        }

        [TearDown]
        public void TearDown()
        {
            Time.timeScale = 1f;
            for (int i = _createdObjects.Count - 1; i >= 0; i--)
            {
                if (_createdObjects[i] != null)
                    UnityEngine.Object.DestroyImmediate(_createdObjects[i]);
            }

            _createdObjects.Clear();
        }

        [Test]
        public void OutcomeGate_BlocksChainDecisionUntilPresentationCompletes()
        {
            Fixture fixture = CreateFixture();
            CombatOutcomePresentationRequest outcome = DriveResponseToOutcomeGate(fixture);

            Assert.That(fixture.StateMachine.Phase, Is.EqualTo(Phase.ApplyOutcome));
            Assert.That(fixture.Orchestrator.PendingOutcomePresentationRequest, Is.SameAs(outcome));
            Assert.That(fixture.Orchestrator.PendingDecisionRequest, Is.Null);
        }

        [Test]
        public void OutcomeCompletion_AdvancesToChainDecision()
        {
            Fixture fixture = CreateFixture();
            CombatOutcomePresentationRequest outcome = DriveResponseToOutcomeGate(fixture);

            Assert.That(outcome.TryComplete(), Is.True);

            Assert.That(fixture.StateMachine.Phase, Is.EqualTo(Phase.ChainDecision));
            Assert.That(fixture.Orchestrator.PendingOutcomePresentationRequest, Is.Null);
            Assert.That(fixture.Orchestrator.PendingDecisionRequest.Kind,
                Is.EqualTo(CombatExchangeDecisionKind.Chain));
        }

        [Test]
        public void OutcomeCompletion_IsAcceptedExactlyOnce()
        {
            Fixture fixture = CreateFixture();
            CombatOutcomePresentationRequest outcome = DriveNoResponseToOutcomeGate(fixture);

            Assert.That(outcome.TryComplete(), Is.True);
            int version = fixture.Exchange.Version;
            Assert.That(outcome.TryComplete(), Is.False);
            Assert.That(fixture.Exchange.Version, Is.EqualTo(version));
        }

        [Test]
        public void ChainDecisionEvent_IsWithheldUntilOutcomeCompletion()
        {
            Fixture fixture = CreateFixture();
            int chainRequests = 0;
            fixture.Orchestrator.ChainDecisionRequested += _ => chainRequests++;
            CombatOutcomePresentationRequest outcome = DriveResponseToOutcomeGate(fixture);

            Assert.That(chainRequests, Is.Zero);
            Assert.That(outcome.TryComplete(), Is.True);
            Assert.That(chainRequests, Is.EqualTo(1));
        }

        [Test]
        public void ResponseSnapshot_ContainsDeclarationsAndClash()
        {
            Fixture fixture = CreateFixture(allyPower: 3, enemyPower: 1);
            CombatOutcomePresentationRequest outcome = DriveResponseToOutcomeGate(fixture);

            Assert.That(outcome.AttackDeclaration.Attacker, Is.SameAs(fixture.Ally));
            Assert.That(outcome.AttackDeclaration.Target, Is.SameAs(fixture.Enemy));
            Assert.That(outcome.ResponseState, Is.EqualTo(CombatResponseState.CounterDeclared));
            Assert.That(outcome.ResponseDeclaration.Responder, Is.SameAs(fixture.Enemy));
            Assert.That(outcome.HasResponse, Is.True);
            Assert.That(outcome.HasClash, Is.True);
        }

        [Test]
        public void AttackerWinSnapshot_ContainsWinnerLoserAndWinningSkill()
        {
            Fixture fixture = CreateFixture(allyPower: 3, enemyPower: 1);
            CombatOutcomePresentationRequest outcome = DriveResponseToOutcomeGate(fixture);

            Assert.That(outcome.Winner, Is.SameAs(fixture.Ally));
            Assert.That(outcome.Loser, Is.SameAs(fixture.Enemy));
            Assert.That(outcome.WinningAction.Actor, Is.SameAs(fixture.Ally));
            Assert.That(outcome.WinningAction.Skill, Is.SameAs(fixture.AllySkill));
            Assert.That(outcome.NextAttackSide, Is.EqualTo(Side.Allies));
        }

        [Test]
        public void DefenderWinSnapshot_TransfersPresentationAuthority()
        {
            Fixture fixture = CreateFixture(allyPower: 1, enemyPower: 3);
            CombatOutcomePresentationRequest outcome = DriveResponseToOutcomeGate(fixture);

            Assert.That(outcome.Winner, Is.SameAs(fixture.Enemy));
            Assert.That(outcome.Loser, Is.SameAs(fixture.Ally));
            Assert.That(outcome.WinningAction.Skill, Is.SameAs(fixture.EnemySkill));
            Assert.That(outcome.NextAttackSide, Is.EqualTo(Side.Enemies));
        }

        [Test]
        public void NoResponseSnapshot_IsUnopposedAndHasNoClashCueRequirement()
        {
            Fixture fixture = CreateFixture();
            CombatOutcomePresentationRequest outcome = DriveNoResponseToOutcomeGate(fixture);

            Assert.That(outcome.ResponseState, Is.EqualTo(CombatResponseState.NoResponse));
            Assert.That(outcome.ResponseDeclaration, Is.Null);
            Assert.That(outcome.ClashResult.Outcome, Is.EqualTo(CombatClashOutcome.Unopposed));
            Assert.That(outcome.HasResponse, Is.False);
            Assert.That(outcome.HasClash, Is.False);
        }

        [Test]
        public void ExecutionSnapshot_ReportsAlreadyAppliedDamage()
        {
            Fixture fixture = CreateFixture(allyDamage: 3);
            bool sawPostDamageStateChange = false;
            fixture.Exchange.OnStateChanged += _ =>
                sawPostDamageStateChange |= fixture.Enemy.HP == 7;
            CombatOutcomePresentationRequest outcome = DriveNoResponseToOutcomeGate(fixture);
            CombatSkillTargetResult target = outcome.ExecutionResult.TargetResults[0];

            Assert.That(outcome.ExecutionResult.WasExecuted, Is.True);
            Assert.That(target.Target, Is.SameAs(fixture.Enemy));
            Assert.That(target.HpBefore, Is.EqualTo(10));
            Assert.That(target.HpAfter, Is.EqualTo(7));
            Assert.That(target.DamageApplied, Is.EqualTo(3));
            Assert.That(fixture.Enemy.HP, Is.EqualTo(7));
            Assert.That(sawPostDamageStateChange, Is.True);
        }

        [Test]
        public void PostureSnapshot_ReportsReactionWithoutPresenterMutation()
        {
            Fixture fixture = CreateFixture();
            CombatOutcomePresentationRequest outcome = DriveResponseToOutcomeGate(fixture);

            Assert.That(outcome.PostureResult.Target, Is.SameAs(fixture.Enemy));
            Assert.That(outcome.PostureResult.PostureBefore, Is.Zero);
            Assert.That(outcome.PostureResult.PostureAfter, Is.EqualTo(1));
            Assert.That(outcome.PostureResult.PostureApplied, Is.EqualTo(1));
        }

        [Test]
        public void StunSnapshot_ReportsAppliedStun()
        {
            Fixture fixture = CreateFixture(maxPosture: 1);
            CombatOutcomePresentationRequest outcome = DriveResponseToOutcomeGate(fixture);

            Assert.That(outcome.StunResult.Target, Is.SameAs(fixture.Enemy));
            Assert.That(outcome.StunResult.StunApplied, Is.True);
            Assert.That(outcome.StunResult.IsStunnedAfter, Is.True);
            Assert.That(fixture.Enemy.IsStunned, Is.True);
        }

        [Test]
        public void AllOutCandidate_IsExposedBeforeFinalization()
        {
            Fixture fixture = CreateFixture(maxPosture: 1);
            CombatOutcomePresentationRequest outcome = DriveResponseToOutcomeGate(fixture);

            Assert.That(outcome.IsAllOutCandidate, Is.True);
            Assert.That(outcome.IsTerminal, Is.False);
            Assert.That(fixture.StateMachine.Phase, Is.EqualTo(Phase.ApplyOutcome));
        }

        [Test]
        public void TerminalOutcome_WaitsForPresentationBeforeExit()
        {
            Fixture fixture = CreateFixture(allyDamage: 10);
            int terminalCalls = 0;
            fixture.Orchestrator.TerminalCompleted += (_, __, ___) => terminalCalls++;
            CombatOutcomePresentationRequest outcome = DriveNoResponseToOutcomeGate(fixture);

            Assert.That(outcome.IsTerminal, Is.True);
            Assert.That(fixture.StateMachine.Phase, Is.EqualTo(Phase.ApplyOutcome));
            Assert.That(terminalCalls, Is.Zero);
        }

        [Test]
        public void TerminalOutcome_CompletesAfterPresentationExactlyOnce()
        {
            Fixture fixture = CreateFixture(allyDamage: 10);
            int terminalCalls = 0;
            fixture.Orchestrator.TerminalCompleted += (_, __, ___) => terminalCalls++;
            CombatOutcomePresentationRequest outcome = DriveNoResponseToOutcomeGate(fixture);

            Assert.That(outcome.TryComplete(), Is.True);
            fixture.Orchestrator.AdvanceUntilBlocked();

            Assert.That(fixture.StateMachine.Phase, Is.EqualTo(Phase.ExitCombat));
            Assert.That(terminalCalls, Is.EqualTo(1));
            Assert.That(outcome.TryComplete(), Is.False);
            Assert.That(terminalCalls, Is.EqualTo(1));
        }

        [Test]
        public void MissingOutcomePresenter_AutoCompletesForHeadlessCompatibility()
        {
            Fixture fixture = CreateFixture();
            fixture.Orchestrator.ApproachPresentationRequested += request => request.TryComplete();
            fixture.Bind();
            fixture.SubmitAllyAttack();

            Assert.That(fixture.Orchestrator.SubmitNoResponse(
                fixture.Orchestrator.PendingDecisionRequest.ExchangeVersion), Is.True);

            Assert.That(fixture.StateMachine.Phase, Is.EqualTo(Phase.ChainDecision));
            Assert.That(fixture.Orchestrator.PendingOutcomePresentationRequest, Is.Null);
        }

        [Test]
        public void SynchronousOutcomeCompletion_IsReentrySafe()
        {
            Fixture fixture = CreateFixture();
            int calls = 0;
            int depth = 0;
            int maximumDepth = 0;
            fixture.Orchestrator.ApproachPresentationRequested += request => request.TryComplete();
            fixture.Orchestrator.OutcomePresentationRequested += request =>
            {
                depth++;
                maximumDepth = Math.Max(maximumDepth, depth);
                calls++;
                Assert.That(request.TryComplete(), Is.True);
                fixture.Orchestrator.AdvanceUntilBlocked();
                depth--;
            };
            fixture.Bind();
            fixture.SubmitAllyAttack();

            Assert.That(fixture.Orchestrator.SubmitNoResponse(
                fixture.Orchestrator.PendingDecisionRequest.ExchangeVersion), Is.True);
            Assert.That(fixture.StateMachine.Phase, Is.EqualTo(Phase.ChainDecision));
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(maximumDepth, Is.EqualTo(1));
        }

        [Test]
        public void SessionSwitch_RejectsStaleOutcomeCompletion()
        {
            Fixture first = CreateFixture();
            CombatOutcomePresentationRequest stale = DriveNoResponseToOutcomeGate(first);
            Fixture second = CreateFixture(orchestrator: first.Orchestrator);

            Assert.That(second.Bind(), Is.True);
            Assert.That(stale.TryComplete(), Is.False);
            Assert.That(second.StateMachine.Phase, Is.EqualTo(Phase.Standoff));
            Assert.That(second.Enemy.HP, Is.EqualTo(second.Enemy.MaxHP));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DirectorBinding_RejectsMissingOrLegacyFinalSession(bool missingSession)
        {
            Fixture fixture = CreateFixture(flowMode: CombatFlowMode.LegacyPlanning);
            CombatDirector director = CreateDisabledDirector();

            Assert.That(director.BindFinalExchange(
                missingSession ? null : fixture.Orchestrator,
                missingSession ? fixture.Session : null), Is.False);
            Assert.That(director.BindFinalExchange(fixture.Orchestrator, fixture.Session), Is.False);
        }

        [Test]
        public void DisabledDirector_CompletesBothPresentationGatesWithoutChangingTimeScale()
        {
            Fixture fixture = CreateFixture();
            Assert.That(fixture.Bind(), Is.True);
            CombatDirector director = CreateDisabledDirector();
            List<CombatFinalPresentationCueKind> cues = new List<CombatFinalPresentationCueKind>();
            director.FinalPresentationCueRaised += cue => cues.Add(cue.Kind);
            Assert.That(director.BindFinalExchange(fixture.Orchestrator, fixture.Session), Is.True);
            float timeScale = Time.timeScale;

            fixture.SubmitAllyAttack();
            Assert.That(fixture.Orchestrator.SubmitNoResponse(
                fixture.Orchestrator.PendingDecisionRequest.ExchangeVersion), Is.True);

            Assert.That(fixture.StateMachine.Phase, Is.EqualTo(Phase.ChainDecision));
            Assert.That(cues, Is.EqualTo(new[]
            {
                CombatFinalPresentationCueKind.Standoff,
                CombatFinalPresentationCueKind.Approach
            }));
            Assert.That(Time.timeScale, Is.EqualTo(timeScale));
        }

        [Test]
        public void AnimatorWithoutController_IsSkippedWithoutProducingAnError()
        {
            GameObject actor = NewObject("Presentation.NoControllerAnimator");
            actor.AddComponent<Animator>();
            CombatantAnimationDriver driver = actor.AddComponent<CombatantAnimationDriver>();
            GameObject directAnimatorActor = NewObject("Presentation.NoControllerFallback");
            directAnimatorActor.AddComponent<Animator>();
            MethodInfo playAttackTrigger = typeof(CombatDirector).GetMethod(
                "PlayAttackTrigger", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(playAttackTrigger, Is.Not.Null);

            driver.PlayAttack();
            playAttackTrigger.Invoke(null, new object[] { directAnimatorActor, null });

            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void AcceptedOvercome_RaisesOnePresentationCueAndRejectedDuplicateRaisesNone()
        {
            Fixture fixture = CreateFixture();
            Assert.That(fixture.Bind(), Is.True);
            CombatDirector director = CreateDisabledDirector();
            int overcomeCues = 0;
            director.FinalPresentationCueRaised += cue =>
            {
                if (cue.Kind == CombatFinalPresentationCueKind.Overcome)
                    overcomeCues++;
            };
            Assert.That(director.BindFinalExchange(fixture.Orchestrator, fixture.Session), Is.True);
            CombatantCombatState state = fixture.Session.GetCombatState(fixture.Ally);
            state.ApplyMentalDelta(-state.MaxMental);

            int version = fixture.Exchange.Version;
            Assert.That(fixture.Orchestrator.TryOvercome(fixture.Ally, version, out _), Is.True);
            Assert.That(overcomeCues, Is.EqualTo(1));
            Assert.That(fixture.Orchestrator.TryOvercome(fixture.Ally, version, out _), Is.False);
            Assert.That(overcomeCues, Is.EqualTo(1));
        }

        [Test]
        public void PanicTransitionOutcome_RaisesOnePresentationCueWithoutRebindReplay()
        {
            Fixture fixture = CreateFixture();
            CombatantCombatState enemyState = fixture.Session.GetCombatState(fixture.Enemy);
            enemyState.ApplyMentalDelta(-95);
            CombatOutcomePresentationRequest outcome = DriveNoResponseToOutcomeGate(fixture);
            Assert.That(outcome.MentalMutationResults[0].PanicApplied, Is.True);
            Assert.That(outcome.MentalMutationResults[0].Target, Is.SameAs(fixture.Enemy));
            Assert.That(enemyState.IsPanicked, Is.True);
            Assert.That(enemyState.CurrentMental, Is.Zero);

            CombatDirector director = CreateActiveDirector();
            int panicCues = 0;
            director.FinalPresentationCueRaised += cue =>
            {
                if (cue.Kind == CombatFinalPresentationCueKind.PanicReaction)
                    panicCues++;
            };

            Assert.That(director.BindFinalExchange(fixture.Orchestrator, fixture.Session), Is.True);
            Assert.That(fixture.Orchestrator.PendingOutcomePresentationRequest, Is.SameAs(outcome));

            FieldInfo activeRequest = typeof(CombatDirector).GetField(
                "_activeFinalOutcomeRequest",
                BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo activeRoutine = typeof(CombatDirector).GetField(
                "_activeFinalOutcomeRoutine",
                BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo bindingId = typeof(CombatDirector).GetField(
                "_finalBindingId",
                BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo playOutcome = typeof(CombatDirector).GetMethod(
                "Co_PlayFinalOutcome",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(new MemberInfo[] { activeRequest, activeRoutine, bindingId, playOutcome }, Has.None.Null);
            Assert.That(activeRequest.GetValue(director), Is.SameAs(outcome));
            Assert.That(activeRoutine.GetValue(director), Is.Not.Null);

            // EditMode does not reliably drive a normal MonoBehaviour coroutine. Pump the
            // existing production iterator after proving the director consumed this outcome.
            director.StopAllCoroutines();
            IEnumerator presentation = (IEnumerator)playOutcome.Invoke(director, new object[]
            {
                bindingId.GetValue(director),
                outcome
            });
            Assert.That(presentation.MoveNext(), Is.True);
            Assert.That(presentation.MoveNext(), Is.True);

            Assert.That(panicCues, Is.EqualTo(1));
            Assert.That(enemyState.IsPanicked, Is.True);
            Assert.That(enemyState.CurrentMental, Is.Zero);
            Assert.That(outcome.TryComplete(), Is.True);
            director.UnbindFinalExchange();
            Assert.That(director.BindFinalExchange(fixture.Orchestrator, fixture.Session), Is.True);
            Assert.That(panicCues, Is.EqualTo(1));
        }

        [Test]
        public void DirectorRebind_ConsumesPendingApproachAfterUnbind()
        {
            Fixture fixture = CreateFixture();
            Assert.That(fixture.Bind(), Is.True);
            CombatDirector firstDirector = CreateDisabledDirector();
            int cues = 0;
            firstDirector.FinalPresentationCueRaised += _ => cues++;
            Assert.That(firstDirector.BindFinalExchange(fixture.Orchestrator, fixture.Session), Is.True);
            firstDirector.UnbindFinalExchange();
            cues = 0;

            fixture.SubmitAllyAttack();
            Assert.That(fixture.Orchestrator.SubmitNoResponse(
                fixture.Orchestrator.PendingDecisionRequest.ExchangeVersion), Is.True);

            Assert.That(fixture.StateMachine.Phase, Is.EqualTo(Phase.Approach));
            Assert.That(cues, Is.Zero);
            CombatDirector replacementDirector = CreateDisabledDirector();
            replacementDirector.FinalPresentationCueRaised += _ => cues++;
            Assert.That(replacementDirector.BindFinalExchange(
                fixture.Orchestrator,
                fixture.Session), Is.True);
            Assert.That(fixture.StateMachine.Phase, Is.EqualTo(Phase.ChainDecision));
            Assert.That(cues, Is.EqualTo(1));
        }

        [Test]
        public void PlayerEnemyDirector_EndToEnd_ReachesPlayerChainDecision()
        {
            Fixture fixture = CreateFixture(allyPower: 3, enemyPower: 1);
            Assert.That(fixture.Bind(), Is.True);
            CombatDirector director = CreateDisabledDirector();
            Assert.That(director.BindFinalExchange(fixture.Orchestrator, fixture.Session), Is.True);
            FinalCombatPlayerCommandController player = new FinalCombatPlayerCommandController();
            FinalCombatEnemyCommandController enemy = new FinalCombatEnemyCommandController();
            Assert.That(player.Bind(fixture.Orchestrator, fixture.Session), Is.True);
            Assert.That(enemy.Bind(fixture.Orchestrator, fixture.Session), Is.True);

            Assert.That(player.SelectActor(fixture.Ally), Is.True);
            Assert.That(player.SelectSkill(fixture.AllySkill), Is.True);
            Assert.That(player.SelectTarget(fixture.Enemy), Is.True);
            Assert.That(player.Confirm(), Is.True);

            Assert.That(fixture.StateMachine.Phase, Is.EqualTo(Phase.ChainDecision));
            Assert.That(player.ViewState.DecisionKind, Is.EqualTo(CombatExchangeDecisionKind.Chain));
            Assert.That(player.ViewState.CanEnd, Is.True);
            Assert.That(fixture.Enemy.HP, Is.EqualTo(9));
        }

        [Test]
        public void Handoff_NextApproachCueUsesReceivingActor()
        {
            Fixture fixture = CreateFixture();
            Assert.That(fixture.Bind(), Is.True);
            CombatDirector director = CreateDisabledDirector();
            CombatFinalPresentationCue latestApproach = null;
            director.FinalPresentationCueRaised += cue =>
            {
                if (cue.Kind == CombatFinalPresentationCueKind.Approach)
                    latestApproach = cue;
            };
            Assert.That(director.BindFinalExchange(fixture.Orchestrator, fixture.Session), Is.True);
            fixture.SubmitAllyAttack();
            Assert.That(fixture.Orchestrator.SubmitNoResponse(
                fixture.Orchestrator.PendingDecisionRequest.ExchangeVersion), Is.True);
            Assert.That(fixture.Orchestrator.Handoff(
                fixture.AllyTwo,
                fixture.AllyTwoSkill,
                true,
                fixture.Exchange.Version), Is.True);
            CombatExchangeDecisionRequest attack = fixture.Orchestrator.PendingDecisionRequest;

            Assert.That(fixture.Orchestrator.SubmitAttackDeclaration(
                new CombatAttackDeclaration(fixture.AllyTwo, fixture.Enemy, fixture.AllyTwoSkill),
                attack.ExchangeVersion), Is.True);
            Assert.That(fixture.Orchestrator.SubmitNoResponse(
                fixture.Orchestrator.PendingDecisionRequest.ExchangeVersion), Is.True);

            Assert.That(latestApproach, Is.Not.Null);
            Assert.That(latestApproach.Actor, Is.SameAs(fixture.AllyTwo));
            Assert.That(latestApproach.Skill, Is.SameAs(fixture.AllyTwoSkill));
        }

        [Test]
        public void EndChain_DoesNotRestoreOrMovePresentationObjects()
        {
            Fixture fixture = CreateFixture();
            CombatOutcomePresentationRequest outcome = DriveNoResponseToOutcomeGate(fixture);
            Assert.That(outcome.TryComplete(), Is.True);
            GameObject sentinel = NewObject("FinalPresentation.PositionSentinel");
            sentinel.transform.position = new Vector3(7f, 3f, -2f);
            Vector3 expected = sentinel.transform.position;

            Assert.That(fixture.Orchestrator.EndChain(fixture.Exchange.Version), Is.True);

            Assert.That(sentinel.transform.position, Is.EqualTo(expected));
            Assert.That(fixture.StateMachine.Phase, Is.EqualTo(Phase.Standoff));
        }

        [Test]
        public void PlayerChainDecision_StartsSlowMotionOnlyAfterOutcomeCompletion_AndContinueRestoresPreviousScale()
        {
            Fixture fixture = CreateFixture();
            EnterPlayerChainSlowMotion(fixture, out CombatDirector director, out FinalCombatPlayerCommandController player);

            Assert.That(fixture.StateMachine.Phase, Is.EqualTo(Phase.ChainDecision));
            Assert.That(player.ViewState.DecisionKind, Is.EqualTo(CombatExchangeDecisionKind.Chain));
            Assert.That(Time.timeScale, Is.EqualTo(0.25f));
            Assert.That(player.ConfirmContinue(), Is.True);
            Assert.That(Time.timeScale, Is.EqualTo(0.75f));
        }

        [Test]
        public void EnemyChainDecision_DoesNotStartPlayerSlowMotion()
        {
            Fixture fixture = CreateFixture(allyPower: 1, enemyPower: 3);
            CombatOutcomePresentationRequest outcome = DriveResponseToOutcomeGate(fixture);
            Time.timeScale = 0.75f;
            CombatDirector director = CreateActiveDirector();
            Assert.That(director.BindFinalExchange(fixture.Orchestrator, fixture.Session), Is.True);

            Assert.That(outcome.TryComplete(), Is.True);

            Assert.That(fixture.StateMachine.Phase, Is.EqualTo(Phase.ChainDecision));
            Assert.That(fixture.Orchestrator.PendingDecisionRequest.ActingSide, Is.EqualTo(Side.Enemies));
            Assert.That(Time.timeScale, Is.EqualTo(0.75f));
        }

        [Test]
        public void TerminalOutcome_DoesNotStartSlowMotion()
        {
            Fixture fixture = CreateFixture(allyDamage: 10);
            CombatOutcomePresentationRequest outcome = DriveNoResponseToOutcomeGate(fixture);
            Time.timeScale = 0.75f;
            CombatDirector director = CreateActiveDirector();
            Assert.That(director.BindFinalExchange(fixture.Orchestrator, fixture.Session), Is.True);

            Assert.That(outcome.TryComplete(), Is.True);

            Assert.That(fixture.StateMachine.Phase, Is.EqualTo(Phase.ExitCombat));
            Assert.That(Time.timeScale, Is.EqualTo(0.75f));
        }

        [Test]
        public void HandoffAndEndChain_RestorePreviousSlowMotionScale()
        {
            Fixture handoffFixture = CreateFixture();
            EnterPlayerChainSlowMotion(
                handoffFixture,
                out CombatDirector handoffDirector,
                out FinalCombatPlayerCommandController handoffPlayer);
            Assert.That(handoffFixture.Orchestrator.Handoff(
                handoffFixture.AllyTwo,
                handoffFixture.AllyTwoSkill,
                true,
                handoffFixture.Exchange.Version), Is.True);
            Assert.That(Time.timeScale, Is.EqualTo(0.75f));

            Fixture endFixture = CreateFixture();
            EnterPlayerChainSlowMotion(
                endFixture,
                out CombatDirector endDirector,
                out FinalCombatPlayerCommandController endPlayer);
            Assert.That(endPlayer.EndChain(), Is.True);
            Assert.That(endFixture.StateMachine.Phase, Is.EqualTo(Phase.Standoff));
            Assert.That(Time.timeScale, Is.EqualTo(0.75f));
        }

        [Test]
        public void AllOut_RestoresSlowMotionBeforeExistingExecution()
        {
            Fixture fixture = CreateFixture(allyPower: 3, enemyPower: 1, maxPosture: 1);
            AddSkill(fixture.Ally, 99, 10, TargetingRule.AllEnemies);
            AddSkill(fixture.AllyTwo, 100, 10, TargetingRule.AllEnemies);
            EnterPlayerChainSlowMotion(fixture, out CombatDirector director, out FinalCombatPlayerCommandController player);

            Assert.That(player.ViewState.CanAllOut, Is.True);
            Assert.That(player.ConfirmAllOut(), Is.True);
            Assert.That(Time.timeScale, Is.EqualTo(0.75f));
            Assert.That(fixture.StateMachine.Phase, Is.EqualTo(Phase.ExitCombat));
            Assert.That(fixture.StateMachine.EndReason, Is.EqualTo(CombatEndReason.Victory));
        }

        [Test]
        public void UnbindAndSessionSwitch_RestorePreviousScaleWithoutOverwritingOtherWriter()
        {
            Fixture unbindFixture = CreateFixture();
            EnterPlayerChainSlowMotion(unbindFixture, out CombatDirector unbindDirector, out FinalCombatPlayerCommandController unbindPlayer);
            unbindDirector.UnbindFinalExchange();
            Assert.That(Time.timeScale, Is.EqualTo(0.75f));

            Fixture switchFixture = CreateFixture();
            EnterPlayerChainSlowMotion(switchFixture, out CombatDirector switchDirector, out FinalCombatPlayerCommandController switchPlayer);
            Fixture replacement = CreateFixture(orchestrator: switchFixture.Orchestrator);
            Assert.That(replacement.Bind(), Is.True);
            Assert.That(Time.timeScale, Is.EqualTo(0.75f));

            Fixture otherWriterFixture = CreateFixture();
            EnterPlayerChainSlowMotion(otherWriterFixture, out CombatDirector otherWriterDirector, out FinalCombatPlayerCommandController otherWriterPlayer);
            Time.timeScale = 0f;
            otherWriterDirector.UnbindFinalExchange();
            Assert.That(Time.timeScale, Is.Zero);
        }

        [Test]
        public void RepeatedPump_DoesNotOverwriteOriginalSlowMotionScale()
        {
            Fixture fixture = CreateFixture();
            EnterPlayerChainSlowMotion(fixture, out CombatDirector director, out FinalCombatPlayerCommandController player);

            fixture.Orchestrator.AdvanceUntilBlocked();
            fixture.Orchestrator.AdvanceUntilBlocked();

            Assert.That(Time.timeScale, Is.EqualTo(0.25f));
            Assert.That(player.EndChain(), Is.True);
            Assert.That(Time.timeScale, Is.EqualTo(0.75f));
        }

        private void EnterPlayerChainSlowMotion(
            Fixture fixture,
            out CombatDirector director,
            out FinalCombatPlayerCommandController player)
        {
            CombatOutcomePresentationRequest outcome = DriveResponseToOutcomeGate(fixture);
            Time.timeScale = 0.75f;
            player = new FinalCombatPlayerCommandController();
            Assert.That(player.Bind(fixture.Orchestrator, fixture.Session), Is.True);
            director = CreateActiveDirector();
            Assert.That(director.BindFinalExchange(fixture.Orchestrator, fixture.Session), Is.True);
            Assert.That(Time.timeScale, Is.EqualTo(0.75f));
            Assert.That(outcome.TryComplete(), Is.True);
            Assert.That(fixture.StateMachine.Phase, Is.EqualTo(Phase.ChainDecision));
            Assert.That(Time.timeScale, Is.EqualTo(0.25f));
        }

        private CombatOutcomePresentationRequest DriveResponseToOutcomeGate(Fixture fixture)
        {
            CombatApproachPresentationRequest approach = null;
            CombatOutcomePresentationRequest outcome = null;
            fixture.Orchestrator.ApproachPresentationRequested += request => approach = request;
            fixture.Orchestrator.OutcomePresentationRequested += request => outcome = request;
            Assert.That(fixture.Bind(), Is.True);
            Assert.That(fixture.SubmitAllyAttack(), Is.True);
            CombatExchangeDecisionRequest response = fixture.Orchestrator.PendingDecisionRequest;
            Assert.That(fixture.Orchestrator.SubmitResponse(
                new CombatResponseDeclaration(fixture.Enemy, fixture.EnemySkill),
                response.ExchangeVersion), Is.True);
            Assert.That(approach, Is.Not.Null);
            Assert.That(approach.TryComplete(), Is.True);
            Assert.That(outcome, Is.Not.Null);
            return outcome;
        }

        private CombatOutcomePresentationRequest DriveNoResponseToOutcomeGate(Fixture fixture)
        {
            CombatApproachPresentationRequest approach = null;
            CombatOutcomePresentationRequest outcome = null;
            fixture.Orchestrator.ApproachPresentationRequested += request => approach = request;
            fixture.Orchestrator.OutcomePresentationRequested += request => outcome = request;
            Assert.That(fixture.Bind(), Is.True);
            Assert.That(fixture.SubmitAllyAttack(), Is.True);
            Assert.That(fixture.Orchestrator.SubmitNoResponse(
                fixture.Orchestrator.PendingDecisionRequest.ExchangeVersion), Is.True);
            Assert.That(approach, Is.Not.Null);
            Assert.That(approach.TryComplete(), Is.True);
            Assert.That(outcome, Is.Not.Null);
            return outcome;
        }

        private Fixture CreateFixture(
            int allyPower = 2,
            int enemyPower = 1,
            int allyDamage = 1,
            int enemyDamage = 1,
            int maxPosture = 3,
            CombatFlowMode flowMode = CombatFlowMode.StandoffClashChain,
            CombatFlowOrchestrator orchestrator = null)
        {
            TestCombatant ally = new TestCombatant(1, Side.Allies);
            TestCombatant allyTwo = new TestCombatant(2, Side.Allies);
            TestCombatant enemy = new TestCombatant(11, Side.Enemies);
            TestSkill allySkill = AddSkill(ally, 1, allyDamage);
            TestSkill allyTwoSkill = AddSkill(allyTwo, 2, allyDamage);
            TestSkill enemySkill = AddSkill(enemy, 11, enemyDamage);
            CombatRuntimeConfig config = new CombatRuntimeConfig(10, 5, maxPosture, 0, 0f, 10f, 1f);
            CombatSession session = new CombatSession(
                StartReason.PlayerFirstHit,
                Side.Allies,
                new InspirationPool(10),
                new CombatEnvironment(),
                flowMode,
                config);
            session.Allies.Add(ally);
            session.Allies.Add(allyTwo);
            session.Enemies.Add(enemy);
            CombatStateMachine stateMachine = new CombatStateMachine(session);

            if (orchestrator == null)
                orchestrator = NewObject("CombatFinalExchangePresentationTests.Orchestrator")
                    .AddComponent<CombatFlowOrchestrator>();

            return new Fixture(
                session,
                stateMachine,
                orchestrator,
                new ZeroRandomSource(),
                new FixedClashInputProvider(allyPower, enemyPower),
                ally,
                allyTwo,
                enemy,
                allySkill,
                allyTwoSkill,
                enemySkill);
        }

        private CombatDirector CreateDisabledDirector()
        {
            CombatDirector director = NewObject("CombatFinalExchangePresentationTests.Director")
                .AddComponent<CombatDirector>();
            director.enabled = false;
            return director;
        }

        private CombatDirector CreateActiveDirector()
        {
            return NewObject("CombatFinalExchangePresentationTests.ActiveDirector")
                .AddComponent<CombatDirector>();
        }

        private GameObject NewObject(string name)
        {
            GameObject value = new GameObject(name);
            _createdObjects.Add(value);
            return value;
        }

        private static TestSkill AddSkill(
            TestCombatant actor,
            int id,
            int damage,
            TargetingRule targeting = TargetingRule.SingleEnemy)
        {
            TestSkill skill = new TestSkill(id, damage, targeting);
            actor.AddSkill(skill);
            return skill;
        }

        private sealed class Fixture
        {
            public CombatSession Session { get; }
            public CombatStateMachine StateMachine { get; }
            public CombatFlowOrchestrator Orchestrator { get; }
            public ZeroRandomSource Random { get; }
            public FixedClashInputProvider ClashInputs { get; }
            public TestCombatant Ally { get; }
            public TestCombatant AllyTwo { get; }
            public TestCombatant Enemy { get; }
            public TestSkill AllySkill { get; }
            public TestSkill AllyTwoSkill { get; }
            public TestSkill EnemySkill { get; }
            public CombatExchangeState Exchange => Session.ExchangeState;

            public Fixture(
                CombatSession session,
                CombatStateMachine stateMachine,
                CombatFlowOrchestrator orchestrator,
                ZeroRandomSource random,
                FixedClashInputProvider clashInputs,
                TestCombatant ally,
                TestCombatant allyTwo,
                TestCombatant enemy,
                TestSkill allySkill,
                TestSkill allyTwoSkill,
                TestSkill enemySkill)
            {
                Session = session;
                StateMachine = stateMachine;
                Orchestrator = orchestrator;
                Random = random;
                ClashInputs = clashInputs;
                Ally = ally;
                AllyTwo = allyTwo;
                Enemy = enemy;
                AllySkill = allySkill;
                AllyTwoSkill = allyTwoSkill;
                EnemySkill = enemySkill;
            }

            public bool Bind()
            {
                return Orchestrator.BindFinalExchange(Session, StateMachine, Random, ClashInputs);
            }

            public bool SubmitAllyAttack()
            {
                CombatExchangeDecisionRequest request = Orchestrator.PendingDecisionRequest;
                return request != null && Orchestrator.SubmitAttackDeclaration(
                    new CombatAttackDeclaration(Ally, Enemy, AllySkill),
                    request.ExchangeVersion);
            }
        }

        private sealed class ZeroRandomSource : ICombatRuleRandomSource
        {
            public int NextInclusive(int minInclusive, int maxInclusive)
            {
                return 0;
            }
        }

        private sealed class FixedClashInputProvider : ICombatClashSideInputProvider
        {
            private readonly int _allyPower;
            private readonly int _enemyPower;

            public FixedClashInputProvider(int allyPower, int enemyPower)
            {
                _allyPower = allyPower;
                _enemyPower = enemyPower;
            }

            public bool TryCreate(
                ICombatant actor,
                ISkill skill,
                bool isCurrentAttackOwner,
                out CombatClashSideInput input)
            {
                input = default;
                if (actor == null || skill == null)
                    return false;

                input = new CombatClashSideInput(
                    actor.Id,
                    skill.Id,
                    actor.Side == Side.Allies ? _allyPower : _enemyPower,
                    skill.Speed,
                    isCurrentAttackOwner);
                return true;
            }
        }

        private sealed class TestSkill : ISkill, ICombatMpCostProvider
        {
            public SkillId Id { get; }
            public string Name => $"Skill-{Id.Value}";
            public int InspirationCost => 0;
            public KeywordMask Keywords => KeywordMask.None;
            public SkillTag Tag => SkillTag.Attack;
            public TargetingRule Targeting { get; }
            public SkillMovementMode MovementMode => SkillMovementMode.None;
            public float DesiredTargetDistance => 0f;
            public float MoveSpeed => 0f;
            public float ActionDelayAfterMove => 0f;
            public int BaseDamage { get; }
            public int BaseStagger => 0;
            public int WeaknessStaggerBonus => 0;
            public int Speed => 1;
            public bool ConsumesTurn => true;
            public int MpCost => 1;

            public TestSkill(int id, int damage, TargetingRule targeting = TargetingRule.SingleEnemy)
            {
                Id = new SkillId(id);
                BaseDamage = damage;
                Targeting = targeting;
            }
        }

        private sealed class TestCombatant : ICombatant, ICombatantRuntimeStateBinding
        {
            private readonly List<ISkill> _skills = new List<ISkill>();
            private CombatantCombatState _state;
            private int _hp = 10;

            public CombatantId Id { get; }
            public Side Side { get; }
            public int HP => _state?.CurrentHp ?? _hp;
            public int MaxHP => 10;
            public KeywordMask Weakness => KeywordMask.None;
            public KeywordMask Resist => KeywordMask.None;
            public int Stagger => 0;
            public int StaggerMax => 0;
            public bool IsStunned { get; private set; }
            public IReadOnlyList<ISkill> Skills => _skills;

            public TestCombatant(int id, Side side)
            {
                Id = new CombatantId(id);
                Side = side;
            }

            public void AddSkill(ISkill skill)
            {
                _skills.Add(skill);
            }

            public void BindCombatState(CombatantCombatState state)
            {
                _state = state;
            }

            public void ApplyDamage(int amount)
            {
                if (_state != null)
                    _state.ApplyDamage(amount);
                else if (amount > 0)
                    _hp = Math.Max(0, _hp - amount);
            }

            public void AddStagger(int amount)
            {
            }

            public void SetStunned(bool value)
            {
                IsStunned = value;
            }

            public void ResetStaggerIfNeededOnStunEnd()
            {
            }
        }
    }
}
#endif

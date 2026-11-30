using System;
using System.Collections.Generic;
using UnityEngine;
using Game.Combat.Actions;
using Game.Combat.Adapters;
using Game.Combat.Data;
using Game.Combat.Effects;
using Game.Combat.Integration;
using Game.Combat.Model;
using Game.Core;
using Game.NonCombat.Progress;

namespace Game.Combat.Core
{
    public sealed class CombatEntryPoint : MonoBehaviour
    {
        [Header("Systems")]
        [SerializeField] private CombatDirector director;
        [SerializeField] private CombatFlowOrchestrator flowOrchestrator;

        [Header("FinalExchange")]
        [SerializeField] private FinalCombatRuntimeConfigSO finalExchangeRuntimeConfig;

        [Header("Skill Book Sources (MVP)")]
        [SerializeField] private SkillDefinitionSO[] skillDefinitions;

        [Header("Default Inspiration")]
        [SerializeField] private int inspirationMax = 10;
        [SerializeField] private int inspirationStart = 3;

        [Header("Field Outcome")]
        [SerializeField] private bool deactivateDefeatedEnemies = true;
        [SerializeField] private bool destroyDefeatedEnemies = false;

        public event Action<CombatSession> OnCombatStarted;
        public event Action<CombatResult> OnCombatEnded;

        public CombatSession ActiveSession { get; private set; }
        public CombatStateMachine ActiveStateMachine { get; private set; }
        public CombatFlowOrchestrator FlowOrchestrator => flowOrchestrator;
        public FinalCombatRuntimeConfigSO FinalExchangeRuntimeConfig => finalExchangeRuntimeConfig;
        public IReadOnlyList<SkillDefinitionSO> RegisteredSkillDefinitions => Array.AsReadOnly(skillDefinitions ?? Array.Empty<SkillDefinitionSO>());

        private SkillBook _book;
        private bool _endedRaised;
        private bool _startingCombat;
        private bool _missingGameStateMachineWarned;
        private bool _missingGameFlowControllerWarned;
        private bool _duplicateStartWarned;
        private FinalCombatEnemyCommandController _finalEnemyCommandController;
        internal bool DeactivateDefeatedFieldObjects => deactivateDefeatedEnemies;
        internal bool DestroyDefeatedFieldObjects => destroyDefeatedEnemies;

        private void Awake()
        {
            if (flowOrchestrator == null)
                flowOrchestrator = FindFirstObjectByType<CombatFlowOrchestrator>();

            CombatWorldLifecycleAdapter.EnsureFor(this);

            _book = new SkillBook();
            if (skillDefinitions == null)
                return;

            for (int i = 0; i < skillDefinitions.Length; i++)
            {
                SkillDefinitionSO skillDefinition = skillDefinitions[i];
                if (skillDefinition != null)
                    _book.Register(new SoSkill(skillDefinition));
            }
        }

        private void Update()
        {
            if (ActiveStateMachine == null)
                return;

            if (!_endedRaised && ActiveStateMachine.Phase == Phase.ExitCombat)
            {
                FinishCombat(ActiveStateMachine.EndReason);
                return;
            }

            if (ActiveSession != null &&
                ActiveSession.FlowMode == CombatFlowMode.StandoffClashChain)
            {
                if (flowOrchestrator == null ||
                    !flowOrchestrator.IsBoundTo(ActiveSession, ActiveStateMachine))
                {
                    return;
                }

                flowOrchestrator.Tick(Time.deltaTime);
            }
            else
            {
                ActiveStateMachine.Tick(Time.deltaTime);
            }

            if (!_endedRaised && ActiveStateMachine.Phase == Phase.ExitCombat)
                FinishCombat(ActiveStateMachine.EndReason);

#if UNITY_EDITOR
            if (UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.F9))
            {
                Debug.Log("<color=cyan>[Debug]</color> 강제 전투 승리!");
                ForceFinishCombat(CombatEndReason.Victory);
            }

            if (UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.F10))
            {
                Debug.Log("<color=red>[Debug]</color> 강제 전투 패배!");
                ForceFinishCombat(CombatEndReason.Defeat);
            }
#endif
        }

        public void ConfirmPlanningFromUI()
        {
            SubmitCurrentTurn();
        }

        public bool SubmitCurrentTurn()
        {
            if (ActiveSession == null)
            {
                Debug.LogWarning("[CombatEntryPoint] SubmitCurrentTurn failed. ActiveSession is null.", this);
                return false;
            }

            if (ActiveStateMachine == null)
            {
                Debug.LogWarning("[CombatEntryPoint] SubmitCurrentTurn failed. ActiveStateMachine is null.", this);
                return false;
            }

            if (ActiveStateMachine.Phase != Phase.Planning)
            {
                Debug.LogWarning($"[CombatEntryPoint] SubmitCurrentTurn ignored. Current phase is {ActiveStateMachine.Phase}.", this);
                return false;
            }

            if (ActiveSession.CurrentTurn == null)
            {
                Debug.LogWarning("[CombatEntryPoint] SubmitCurrentTurn failed. CurrentTurn is null.", this);
                return false;
            }

            CombatTurn turn = ActiveSession.CurrentTurn;
            if (turn.Lifecycle != CombatTurnLifecycle.Planning)
            {
                Debug.LogWarning(
                    $"[CombatEntryPoint] SubmitCurrentTurn ignored. Turn {ActiveSession.TurnIndex} is {turn.Lifecycle}.",
                    this);
                return false;
            }

            Dictionary<CombatantId, ActionPlan> committedPlans = new(turn.Plans);
            if (!AddExplicitNonePlansForActorsUnableToAct(ActiveSession.Allies, committedPlans) ||
                !AddExplicitNonePlansForActorsUnableToAct(ActiveSession.Enemies, committedPlans))
            {
                Debug.LogWarning("[CombatEntryPoint] SubmitCurrentTurn rejected. A living actor with usable skills has no committed plan.", this);
                return false;
            }

            if (!CombatPlanValidator.TryNormalizeCommittedPlans(
                    ActiveSession,
                    committedPlans,
                    out Dictionary<CombatantId, ActionPlan> normalizedPlans,
                    out string validationError))
            {
                Debug.LogWarning($"[CombatEntryPoint] SubmitCurrentTurn rejected. {validationError}", this);
                return false;
            }

            if (!turn.TryReplacePlans(normalizedPlans) || !turn.TrySubmit())
            {
                Debug.LogWarning("[CombatEntryPoint] SubmitCurrentTurn lost the Planning lifecycle race.", this);
                return false;
            }

            if (!CombatTurnResolver.ResolveTurn(ActiveSession))
            {
                Debug.LogError($"[CombatEntryPoint] Turn {ActiveSession.TurnIndex} calculation failed. Resolution was not entered.", this);
                return false;
            }

            if (!ActiveStateMachine.ConfirmPlanning())
            {
                Debug.LogError($"[CombatEntryPoint] Turn {ActiveSession.TurnIndex} resolved but the state machine rejected Resolution entry.", this);
                return false;
            }

            Debug.Log(
                $"[CombatEntryPoint] Turn submitted. Turn={ActiveSession.TurnIndex}, " +
                $"Events={ActiveSession.CurrentTurn.Events.Count}, " +
                $"Playbook={ActiveSession.CurrentTurn.Playbook.Count}",
                this
            );

            return true;
        }

        public bool TryExecutePreparedTerminalDecision()
        {
            CombatStateMachine stateMachine = ActiveStateMachine;
            if (_endedRaised || ActiveSession == null || stateMachine == null ||
                !stateMachine.TryExecutePreparedTerminalDecision())
            {
                return false;
            }

            FinishCombat(stateMachine.EndReason);
            return _endedRaised;
        }

        private static bool AddExplicitNonePlansForActorsUnableToAct(
            IReadOnlyList<ICombatant> actors,
            Dictionary<CombatantId, ActionPlan> plans)
        {
            for (int i = 0; i < actors.Count; i++)
            {
                ICombatant actor = actors[i];
                if (actor == null)
                    return false;

                if (plans.ContainsKey(actor.Id))
                    continue;

                bool hasUsableSkill = false;
                if (actor.Skills != null)
                {
                    for (int skillIndex = 0; skillIndex < actor.Skills.Count; skillIndex++)
                    {
                        if (actor.Skills[skillIndex] != null)
                        {
                            hasUsableSkill = true;
                            break;
                        }
                    }
                }

                if (actor.HP > 0 && !actor.IsStunned && hasUsableSkill)
                    return false;

                plans.Add(actor.Id, new ActionPlan(PlannedAction.None, PlannedAction.None));
            }

            return true;
        }

        public bool StartCombatFromField(
            List<GameObject> allyFieldObjects,
            List<GameObject> enemyFieldObjects,
            StartReason reason,
            Side initiativeSide,
            OpeningEffectSO openingEffectOrNull)
        {
            CombatStartRequest request = new CombatStartRequest(
                reason,
                initiativeSide,
                inspirationMax,
                inspirationStart,
                openingEffectOrNull
            );

            AddFieldObjects(request.AllyFieldObjects, allyFieldObjects);
            AddFieldObjects(request.EnemyFieldObjects, enemyFieldObjects);

            return StartCombat(request);
        }

        public bool StartCombat(CombatStartRequest request)
        {
            int requestedAllyCount = request != null && request.AllyFieldObjects != null ? request.AllyFieldObjects.Count : 0;
            int requestedEnemyCount = request != null && request.EnemyFieldObjects != null ? request.EnemyFieldObjects.Count : 0;

            if (_startingCombat || ActiveSession != null || ActiveStateMachine != null)
            {
                WarnDuplicateStartBlocked(request, requestedAllyCount, requestedEnemyCount);
                return false;
            }

            if (request == null)
            {
                LogStartRejected("request is null", null, 0, 0, 0, 0);
                return false;
            }

            GameStateMachine stateMachine = GameStateMachine.Instance;
            GameFlowController gameFlow = GameFlowController.Instance;
            if (stateMachine == null)
            {
                LogStartRejected("required GameStateMachine is missing", request, requestedAllyCount, requestedEnemyCount, 0, 0);
                return false;
            }

            if (gameFlow == null)
            {
                LogStartRejected("required GameFlowController is missing", request, requestedAllyCount, requestedEnemyCount, 0, 0);
                return false;
            }

            if (!stateMachine.Is(GameState.Exploration))
            {
                LogStartRejected($"global GameState is {stateMachine.Current}, not Exploration", request, requestedAllyCount, requestedEnemyCount, 0, 0);
                return false;
            }

            if (request.FlowMode == CombatFlowMode.StandoffClashChain)
            {
                if (!PersistentSkillCombatLoadoutBridge.TryApplyForProduction(request, skillDefinitions, this, out string skillError))
                {
                    LogStartRejected(skillError, request, requestedAllyCount, requestedEnemyCount, 0, 0);
                    return false;
                }
            }
            else PersistentSkillCombatLoadoutBridge.ApplyToRequest(request, skillDefinitions, this);

            if (!TryNormalizeRequest(request, out NormalizedCombatStart normalized, out string normalizationError, out GameObject normalizationOffender))
            {
                LogStartRejected(
                    normalizationError,
                    request,
                    requestedAllyCount,
                    requestedEnemyCount,
                    normalized != null ? normalized.Allies.Length : 0,
                    normalized != null ? normalized.Enemies.Length : 0,
                    normalizationOffender);
                return false;
            }

            if (!TryValidateRoster(normalized, out string validationError, out GameObject validationOffender))
            {
                LogStartRejected(
                    validationError,
                    request,
                    requestedAllyCount,
                    requestedEnemyCount,
                    normalized.Allies.Length,
                    normalized.Enemies.Length,
                    validationOffender);
                return false;
            }

            _startingCombat = true;
            _endedRaised = false;
            CombatSession createdSession = null;
            CombatStateMachine createdStateMachine = null;
            bool orchestratorBound = false;
            bool phaseSubscribed = false;
            bool directorSubscribed = false;
            bool finalDirectorBound = false;
            bool finalEnemyBound = false;

            try
            {
                CombatStartRequest startupRequest = normalized.CreateRequest();
                EnemyCombatProvenanceBridge.PrepareRequest(startupRequest, this);
                FieldCombatantFactory factory = new FieldCombatantFactory(_book);
                (createdSession, createdStateMachine) = CombatBootstrapper.StartCombat(startupRequest, _book, factory,
                    session =>
                    {
                        VerifyConstructedRoster(session, normalized);
                        InitializeProductionHandBp(session, startupRequest);
                    });

                if (createdSession == null)
                    throw new InvalidOperationException("CombatBootstrapper returned a null CombatSession.");

                if (createdStateMachine == null)
                    throw new InvalidOperationException("CombatBootstrapper returned a null CombatStateMachine.");

                VerifyConstructedRoster(createdSession, normalized);
                createdSession.EnableHandoffEligibilityLedger();

                ActiveSession = createdSession;
                ActiveStateMachine = createdStateMachine;
                CombatWorldLifecycleAdapter.PrepareEncounterOwner(
                    this,
                    createdSession,
                    normalized.EncounterOwnerOrNull);

                // FinalExchange can advance from Standoff as soon as its command owners bind.
                // Establish the policy-required Exploration -> CombatPlanning transition while
                // the bootstrap phase is still stable, before any binding can request resolving.
                createdStateMachine.OnPhaseChanged += HandleCombatPhaseChanged;
                phaseSubscribed = true;

                if (!TrySynchronizeGlobalCombatState(createdStateMachine.Phase))
                    throw new InvalidOperationException($"Global combat state synchronization failed for phase {createdStateMachine.Phase}.");

                if (flowOrchestrator != null)
                {
                    orchestratorBound = true;
                    flowOrchestrator.BindSession(createdSession);
                }

                if (createdSession.FlowMode == CombatFlowMode.StandoffClashChain &&
                    (flowOrchestrator == null ||
                     !flowOrchestrator.IsBoundTo(createdSession, createdStateMachine)))
                {
                    throw new InvalidOperationException(
                        "FinalExchange combat requires a bound CombatFlowOrchestrator.");
                }

                if (createdSession.FlowMode == CombatFlowMode.StandoffClashChain)
                {
                    if (director == null || !director.BindFinalExchange(flowOrchestrator, createdSession))
                        throw new InvalidOperationException("FinalExchange combat requires a bound CombatDirector.");

                    finalDirectorBound = true;
                    _finalEnemyCommandController = new FinalCombatEnemyCommandController();
                    if (!_finalEnemyCommandController.BindForStartup(flowOrchestrator, createdSession))
                        throw new InvalidOperationException("FinalExchange combat requires a bound enemy command controller.");

                    finalEnemyBound = true;
                }
                else if (director != null)
                {
                    createdStateMachine.OnRequireResolutionPlay += director.PlayResolution;
                    createdStateMachine.OnRequireApproachPlay += director.PlayApproach;
                    directorSubscribed = true;
                }

                if (!TrySynchronizeGlobalCombatState(createdStateMachine.Phase))
                    throw new InvalidOperationException($"Global combat state synchronization failed for phase {createdStateMachine.Phase}.");

                Debug.Log(
                    $"[CombatEntryPoint] Combat started. Reason={normalized.Reason}, Initiative={normalized.InitiativeSide}, " +
                    $"Allies={createdSession.Allies.Count}, Enemies={createdSession.Enemies.Count}",
                    this);

                RaiseCombatStarted(createdSession);
                // The opt-in event may construct validation-only hand and BP runtime state.
                // Only after it completes may an enemy opening declaration consume the session.
                _finalEnemyCommandController?.ActivateStartupRequests();
                _duplicateStartWarned = false;
                return true;
            }
            catch (Exception exception)
            {
                createdSession?.AbortStartup();
                RollbackStartup(
                    createdStateMachine,
                    orchestratorBound,
                    phaseSubscribed,
                    directorSubscribed,
                    finalDirectorBound,
                    finalEnemyBound);
                Debug.LogError(
                    $"[CombatEntryPoint] Combat startup rolled back. Reason={request.Reason}, " +
                    $"requestedAllies={requestedAllyCount}, requestedEnemies={requestedEnemyCount}, " +
                    $"validAllies={normalized.Allies.Length}, validEnemies={normalized.Enemies.Length}, " +
                    $"failure={exception.GetType().Name}: {exception.Message}\nOriginal exception stack:\n{exception.StackTrace}",
                    this);
                return false;
            }
            finally
            {
                _startingCombat = false;
            }
        }

        private void InitializeProductionHandBp(CombatSession session, CombatStartRequest request)
        {
            FinalCombatRuntimeConfigSO config = finalExchangeRuntimeConfig;
            if (session.FlowMode != CombatFlowMode.StandoffClashChain || config == null || !config.EnableProductionHandBp)
                return;
            if (session.IsCombatEnded || session.Allies.Count < 1 || session.Allies.Count > 3 || session.Enemies.Count < 1 ||
                session.HasProductionHandBpInitialization || session.HasHandValidation ||
                session.BpRuntime != null || session.ExchangeState.DeclarationId != 0)
                throw new InvalidOperationException("Production Hand/BP requires a fresh session before its first declaration.");
            if (config.NormalHandCapacity < 0 || config.ClashHandCapacity < 0 ||
                (long)config.NormalHandCapacity + config.ClashHandCapacity == 0 ||
                config.BpMaximum <= 0 || config.BpRoundCyclesPerGain <= 0 || config.BpMaximumInvestment <= 0 ||
                config.HandCardRules.Count == 0)
                throw new InvalidOperationException("Production Hand/BP configuration is incomplete: author capacities, card rules and positive BP limits/cycle.");

            if (flowOrchestrator == null || config.ClashAttackerDurability <= 0 ||
                config.ClashResponderDurability <= 0 || config.ClashMaxComparisons <= 0 ||
                config.ClashDecisionDurationSeconds <= 0f || float.IsNaN(config.ClashDecisionDurationSeconds) ||
                float.IsInfinity(config.ClashDecisionDurationSeconds) ||
                config.FinalSkillPolicy != FinalCombatRuntimeConfigSO.ClashFinalSkillPolicy.LastCommittedWinningSkill ||
                config.TimeoutAttackPolicy != FinalCombatRuntimeConfigSO.ClashTimeoutAttackPolicy.FirstAvailableSkill)
                throw new InvalidOperationException("Production Hand/BP requires an orchestrator and explicit, valid Clash durability, comparison limit, timeout and skill policies before opening effects.");

            HashSet<string> enemyHandSources = new(StringComparer.Ordinal);
            foreach (string sourceKey in config.EnemyHandSourceKeys)
                if (string.IsNullOrWhiteSpace(sourceKey) || !enemyHandSources.Add(sourceKey.Trim()))
                    throw new InvalidOperationException("Production enemy Hand source keys must be non-empty and unique.");

            HashSet<string> characterIds = new(StringComparer.Ordinal);
            for (int i = 0; i < session.Allies.Count; i++)
            {
                GameObject field = request.AllyFieldObjects[i];
                bool hasId = request.TryGetAllyCharacterId(field, out string id) && !string.IsNullOrWhiteSpace(id);
                bool uniqueId = hasId && characterIds.Add(id.Trim());
                bool hasBoundId = session.TryGetAllyCharacterId(session.Allies[i], out string boundId);
                bool boundIdMatches = hasId && hasBoundId && boundId == id.Trim();
                bool hasSnapshot = request.TryGetAllyLoadoutSnapshot(field, out CombatSkillLoadoutSnapshot snapshot);
                int skillCount = hasSnapshot ? snapshot.Skills.Count : 0;
                if (!hasId || !uniqueId || !boundIdMatches || !hasSnapshot || skillCount == 0)
                {
                    CharacterSkillSaveParticipant skillOwner = CharacterSkillSaveParticipant.Instance;
                    int equippedCount = skillOwner != null && hasId ? skillOwner.Runtime.GetEquippedSkills(id).Count : -1;
                    int acquiredCount = skillOwner != null && hasId ? skillOwner.Runtime.GetAcquiredSkills(id).Count : -1;
                    throw new InvalidOperationException(
                        $"Production Hand/BP ally {i} requires a unique Character ID and an equipped skill snapshot. " +
                        $"field={field.name}, hasId={hasId}, uniqueId={uniqueId}, hasBoundId={hasBoundId}, " +
                        $"boundIdMatches={boundIdMatches}, hasSnapshot={hasSnapshot}, skillCount={skillCount}, " +
                        $"characterId={(hasId ? id : "<missing>")}, hasSkillOwner={skillOwner != null}, " +
                        $"equippedCount={equippedCount}, acquiredCount={acquiredCount}.");
                }
            }

            var rules = new Dictionary<SkillDefinitionSO, FinalCombatRuntimeConfigSO.HandCardRule>();
            HashSet<string> keys = new(StringComparer.Ordinal);
            foreach (var rule in config.HandCardRules)
            {
                if (rule?.Skill == null || string.IsNullOrWhiteSpace(rule.Skill.PersistentKey) ||
                    !keys.Add(rule.Skill.PersistentKey) || !IsRegisteredDefinition(rule.Skill) || rule.Copies <= 0 ||
                    !Enum.IsDefined(typeof(CombatCardKind), rule.Kind))
                    throw new InvalidOperationException("Production Hand/BP has a missing, duplicate or unregistered card rule.");
                rules.Add(rule.Skill, rule);
            }
            var ultimateDefinitions = new HashSet<SkillDefinitionSO>();
            foreach (SkillDefinitionSO skill in config.UltimateSkills)
                if (skill == null || !IsRegisteredDefinition(skill) || !ultimateDefinitions.Add(skill))
                    throw new InvalidOperationException("Production Hand/BP has a missing, duplicate or unregistered Ultimate mapping.");

            var hands = new Dictionary<ICombatant, List<CombatHandEntry>>();
            var ultimates = new Dictionary<ICombatant, ISkill>();
            var enhancements = new List<CombatBpEnhancementEntry>();
            var actors = new List<ICombatant>(session.Allies);
            actors.AddRange(session.Enemies);
            // Prepare and validate every actor before publishing any runtime state.
            foreach (ICombatant actor in actors)
            {
                if (actor?.Skills == null || actor.Skills.Count == 0)
                    throw new InvalidOperationException("Production Hand/BP requires non-empty participant skill snapshots.");
                long count = 0;
                bool canDraw = false;
                var entries = new List<CombatHandEntry>();
                foreach (ISkill skill in actor.Skills)
                {
                    if (skill is not SoSkill soSkill || !IsRegisteredDefinition(soSkill.Definition))
                        throw new InvalidOperationException($"Production participant {actor.Id.Value} requires registered authored skills.");
                    if (rules.TryGetValue(soSkill.Definition, out var rule))
                    {
                        count += rule.Copies;
                        canDraw |= rule.Kind == CombatCardKind.Normal ? config.NormalHandCapacity > 0 : config.ClashHandCapacity > 0;
                    }
                    else if (actor.Side == Side.Enemies)
                    {
                        // Legacy enemies lack authored card classifications; retain both existing uses.
                        count += 2;
                        canDraw |= config.NormalHandCapacity > 0 || config.ClashHandCapacity > 0;
                    }
                    else
                        throw new InvalidOperationException($"Production Hand/BP has no explicit card rule for participant {actor.Id.Value} skill {skill.Id.Value}.");
                    if (count > int.MaxValue)
                        throw new InvalidOperationException("Production Hand/BP card count exceeds runtime capacity.");
                    if (!Enum.IsDefined(typeof(CombatBpEnhancementKind), soSkill.Definition.BpEnhancementKind) ||
                        soSkill.Definition.BpEnhancementPerPoint < 0 ||
                        soSkill.Definition.BpEnhancementKind != CombatBpEnhancementKind.None && soSkill.Definition.BpEnhancementPerPoint == 0)
                        throw new InvalidOperationException("Production Hand/BP skill enhancement data is invalid.");
                    if (soSkill.Definition.BpEnhancementKind != CombatBpEnhancementKind.None)
                        enhancements.Add(new CombatBpEnhancementEntry(skill, soSkill.Definition.BpEnhancementKind, soSkill.Definition.BpEnhancementPerPoint));
                    if (ultimateDefinitions.Contains(soSkill.Definition) && !ultimates.TryAdd(actor, skill))
                        throw new InvalidOperationException("Production Hand/BP permits only one configured Ultimate per participant.");
                }
                if (!canDraw)
                    throw new InvalidOperationException($"Production Hand/BP participant {actor.Id.Value} has no drawable cards for the configured capacities.");
                hands.Add(actor, entries);
            }
            foreach (var pair in hands)
            {
                foreach (ISkill skill in pair.Key.Skills)
                {
                    if (rules.TryGetValue(((SoSkill)skill).Definition, out var rule))
                        for (int copy = 0; copy < rule.Copies; copy++) pair.Value.Add(new CombatHandEntry(skill, rule.Kind));
                    else
                    {
                        pair.Value.Add(new CombatHandEntry(skill, CombatCardKind.Normal));
                        pair.Value.Add(new CombatHandEntry(skill, CombatCardKind.Clash));
                    }
                }
            }
            for (int i = 0; i < actors.Count; i++)
                if (hands.TryGetValue(actors[i], out var handEntries) &&
                    !session.TryEnableHandValidation(actors[i], handEntries, config.NormalHandCapacity,
                        config.ClashHandCapacity, unchecked(config.HandSeed + i)))
                    throw new InvalidOperationException("Production Hand initialization was rejected.");
            if (!session.TryEnableBpValidation(new CombatBpValidationConfig(config.BpMaximum,
                    config.BpRoundCyclesPerGain, config.BpMaximumInvestment), enhancements))
                throw new InvalidOperationException("Production BP initialization was rejected.");
            foreach (var pair in ultimates)
                if (!session.TryAssignUltimateSkill(pair.Key, pair.Value))
                    throw new InvalidOperationException("Production Ultimate assignment was rejected.");
            session.ProductionClashConfig = new CombatClashSeriesConfig(config.ClashAttackerDurability,
                config.ClashResponderDurability, config.ClashMaxComparisons);
            session.ProductionClashDecisionDuration = config.ClashDecisionDurationSeconds;
            session.HasProductionHandBpInitialization = true;
        }

        private bool IsRegisteredDefinition(SkillDefinitionSO definition)
        {
            if (skillDefinitions == null) return false;
            foreach (SkillDefinitionSO registered in skillDefinitions)
                if (ReferenceEquals(registered, definition)) return true;
            return false;
        }

        private static void AddFieldObjects(List<GameObject> destination, List<GameObject> source)
        {
            if (destination == null || source == null)
                return;

            for (int i = 0; i < source.Count; i++)
            {
                GameObject fieldObject = source[i];
                if (fieldObject == null || destination.Contains(fieldObject))
                    continue;

                destination.Add(fieldObject);
            }
        }

        private bool TryNormalizeRequest(
            CombatStartRequest request,
            out NormalizedCombatStart normalized,
            out string error,
            out GameObject offendingObject)
        {
            normalized = null;
            error = null;
            offendingObject = null;

            List<GameObject> uniqueAllies = CollectUniqueNonNull(request.AllyFieldObjects);
            List<GameObject> uniqueEnemies = CollectUniqueNonNull(request.EnemyFieldObjects);
            HashSet<GameObject> allySet = new HashSet<GameObject>(uniqueAllies);

            GameObject[] activeAllies = FilterActive(uniqueAllies);
            GameObject[] activeEnemies = FilterActive(uniqueEnemies);

            int resolvedInspirationMax = request.InspirationMax > 0
                ? request.InspirationMax
                : Mathf.Max(1, inspirationMax);
            int resolvedDefaultStart = Mathf.Clamp(inspirationStart, 0, resolvedInspirationMax);
            int resolvedInspirationStart = request.InspirationStart >= 0
                ? Mathf.Clamp(request.InspirationStart, 0, resolvedInspirationMax)
                : resolvedDefaultStart;
            CombatRuntimeConfig resolvedRuntimeConfig = request.RuntimeConfig;
            if (request.FlowMode == CombatFlowMode.StandoffClashChain)
            {
                if (finalExchangeRuntimeConfig == null ||
                    !finalExchangeRuntimeConfig.SupportsFinalExchangeSkills())
                {
                    error = "FinalExchange requires a valid authored FinalCombatRuntimeConfigSO";
                    return false;
                }

                resolvedRuntimeConfig = finalExchangeRuntimeConfig.CreateRuntimeConfig();
            }

            normalized = new NormalizedCombatStart(
                request.Reason,
                request.InitiativeSide,
                resolvedInspirationMax,
                resolvedInspirationStart,
                request.OpeningEffectOrNull,
                request.FlowMode,
                resolvedRuntimeConfig,
                request.EncounterOwnerOrNull,
                request,
                activeAllies,
                activeEnemies);

            for (int i = 0; i < uniqueEnemies.Count; i++)
            {
                GameObject enemy = uniqueEnemies[i];
                if (!allySet.Contains(enemy))
                    continue;

                offendingObject = enemy;
                error = "the same field object was assigned to both ally and enemy sides";
                return false;
            }

            if (activeAllies.Length == 0)
            {
                error = uniqueAllies.Count == 0
                    ? "request contains no non-null allies"
                    : "every ally was removed because inactive field objects are not eligible";
                return false;
            }

            if (activeEnemies.Length == 0)
            {
                error = uniqueEnemies.Count == 0
                    ? "request contains no non-null enemies"
                    : "every enemy was removed because inactive field objects are not eligible";
                return false;
            }

            return true;
        }

        private static List<GameObject> CollectUniqueNonNull(List<GameObject> source)
        {
            int capacity = source != null ? source.Count : 0;
            List<GameObject> result = new List<GameObject>(capacity);
            HashSet<GameObject> seen = new HashSet<GameObject>();

            if (source == null)
                return result;

            for (int i = 0; i < source.Count; i++)
            {
                GameObject candidate = source[i];
                if (candidate != null && seen.Add(candidate))
                    result.Add(candidate);
            }

            return result;
        }

        private static GameObject[] FilterActive(List<GameObject> source)
        {
            List<GameObject> active = new List<GameObject>(source.Count);
            for (int i = 0; i < source.Count; i++)
            {
                GameObject candidate = source[i];
                if (candidate != null && candidate.activeInHierarchy)
                    active.Add(candidate);
            }

            return active.ToArray();
        }

        private static bool TryValidateRoster(
            NormalizedCombatStart normalized,
            out string error,
            out GameObject offendingObject)
        {
            error = null;
            offendingObject = null;
            ValidateSide(normalized.Allies, "ally", ref error, ref offendingObject);
            ValidateSide(normalized.Enemies, "enemy", ref error, ref offendingObject);
            return error == null;
        }

        private static void ValidateSide(
            GameObject[] fieldObjects,
            string sideName,
            ref string firstError,
            ref GameObject firstOffender)
        {
            for (int i = 0; i < fieldObjects.Length; i++)
            {
                GameObject fieldObject = fieldObjects[i];
                if (TryValidateFieldCombatant(fieldObject, out string validationError) || firstError != null)
                    continue;

                firstError = $"{sideName} combatant {validationError}";
                firstOffender = fieldObject;
            }
        }

        private static bool TryValidateFieldCombatant(GameObject fieldObject, out string error)
        {
            error = null;
            try
            {
                HpAccessor accessor = HpAccessor.TryCreate(fieldObject);
                if (accessor == null || !accessor.IsValid || accessor.SourceComponent == null)
                {
                    error = "cannot be adapted through the HP accessor contract";
                    return false;
                }

                int hp = accessor.GetHp();
                int maxHp = accessor.GetMaxHpOrCurrent();
                if (maxHp <= 0 || hp < 0 || hp > maxHp)
                {
                    error = $"has an invalid HP source (HP={hp}, MaxHP={maxHp})";
                    return false;
                }

                return true;
            }
            catch (Exception exception)
            {
                error = $"has an unreadable HP source ({exception.GetType().Name}: {exception.Message})";
                return false;
            }
        }

        private static void VerifyConstructedRoster(CombatSession session, NormalizedCombatStart normalized)
        {
            if (session.Allies.Count != normalized.Allies.Length || session.Enemies.Count != normalized.Enemies.Length)
            {
                throw new InvalidOperationException(
                    $"Constructed roster count mismatch. Expected {normalized.Allies.Length}v{normalized.Enemies.Length}, " +
                    $"received {session.Allies.Count}v{session.Enemies.Count}.");
            }

            HashSet<int> combatantIds = new HashSet<int>();
            VerifyConstructedSide(session.Allies, normalized.Allies, Side.Allies, combatantIds);
            VerifyConstructedSide(session.Enemies, normalized.Enemies, Side.Enemies, combatantIds);
        }

        private static void VerifyConstructedSide(
            List<ICombatant> combatants,
            GameObject[] expectedFieldObjects,
            Side expectedSide,
            HashSet<int> combatantIds)
        {
            for (int i = 0; i < expectedFieldObjects.Length; i++)
            {
                ICombatant combatant = combatants[i];
                FieldCombatantAdapter adapter = combatant as FieldCombatantAdapter;
                if (adapter == null || adapter.FieldObject != expectedFieldObjects[i] || combatant.Side != expectedSide)
                    throw new InvalidOperationException($"Constructed {expectedSide} roster differs from the normalized request at index {i}.");

                if (!combatantIds.Add(combatant.Id.Value))
                    throw new InvalidOperationException($"Duplicate CombatantId {combatant.Id.Value} was produced.");
            }
        }

        private void RollbackStartup(
            CombatStateMachine stateMachine,
            bool orchestratorBound,
            bool phaseSubscribed,
            bool directorSubscribed,
            bool finalDirectorBound,
            bool finalEnemyBound)
        {
            if (stateMachine != null && phaseSubscribed)
                stateMachine.OnPhaseChanged -= HandleCombatPhaseChanged;

            if (stateMachine != null && director != null && directorSubscribed)
            {
                stateMachine.OnRequireResolutionPlay -= director.PlayResolution;
                stateMachine.OnRequireApproachPlay -= director.PlayApproach;
            }

            if (finalEnemyBound)
                _finalEnemyCommandController?.Unbind();
            _finalEnemyCommandController = null;

            if (finalDirectorBound)
                director?.UnbindFinalExchange();

            if (orchestratorBound && flowOrchestrator != null)
                flowOrchestrator.BindSession(null);

            ActiveSession = null;
            ActiveStateMachine = null;
            _endedRaised = false;

            GameStateMachine state = GameStateMachine.Instance;
            if (state != null && state.IsCombatState() && GameFlowController.Instance != null)
            {
                try
                {
                    GameFlowController.Instance.EnterExploration();
                }
                catch (Exception exception)
                {
                    Debug.LogError($"[CombatEntryPoint] Failed to restore Exploration during startup rollback: {exception.Message}", this);
                }
            }
        }

        private void RaiseCombatStarted(CombatSession session)
        {
            Action<CombatSession> handlers = OnCombatStarted;
            if (handlers == null)
                return;

            Delegate[] invocationList = handlers.GetInvocationList();
            for (int i = 0; i < invocationList.Length; i++)
            {
                try
                {
                    ((Action<CombatSession>)invocationList[i]).Invoke(session);
                }
                catch (Exception exception)
                {
                    Debug.LogError($"[CombatEntryPoint] OnCombatStarted subscriber failed: {exception}", this);
                }
            }
        }

        private void LogStartRejected(
            string rejection,
            CombatStartRequest request,
            int requestedAllies,
            int requestedEnemies,
            int validAllies,
            int validEnemies,
            GameObject offendingObject = null)
        {
            Debug.LogWarning(
                $"[CombatEntryPoint] Combat start rejected. rejection={rejection}; " +
                $"reason={(request != null ? request.Reason.ToString() : "<null request>")}; " +
                $"requestedAllies={requestedAllies}; requestedEnemies={requestedEnemies}; " +
                $"validAllies={validAllies}; validEnemies={validEnemies}; " +
                $"offender={(offendingObject != null ? offendingObject.name : "<none>")}.",
                this);
        }

        private sealed class NormalizedCombatStart
        {
            public readonly StartReason Reason;
            public readonly Side InitiativeSide;
            public readonly int InspirationMax;
            public readonly int InspirationStart;
            public readonly OpeningEffectSO OpeningEffectOrNull;
            public readonly CombatFlowMode FlowMode;
            public readonly CombatRuntimeConfig RuntimeConfig;
            public readonly UnityEngine.Object EncounterOwnerOrNull;
            private readonly CombatStartRequest _sourceRequest;
            public readonly GameObject[] Allies;
            public readonly GameObject[] Enemies;

            public NormalizedCombatStart(
                StartReason reason,
                Side initiativeSide,
                int inspirationMax,
                int inspirationStart,
                OpeningEffectSO openingEffectOrNull,
                CombatFlowMode flowMode,
                CombatRuntimeConfig runtimeConfig,
                UnityEngine.Object encounterOwnerOrNull,
                CombatStartRequest sourceRequest,
                GameObject[] allies,
                GameObject[] enemies)
            {
                Reason = reason;
                InitiativeSide = initiativeSide;
                InspirationMax = inspirationMax;
                InspirationStart = inspirationStart;
                OpeningEffectOrNull = openingEffectOrNull;
                FlowMode = flowMode;
                RuntimeConfig = runtimeConfig;
                EncounterOwnerOrNull = encounterOwnerOrNull;
                _sourceRequest = sourceRequest;
                Allies = allies;
                Enemies = enemies;
            }

            public CombatStartRequest CreateRequest()
            {
                CombatStartRequest request = new CombatStartRequest(
                    Reason,
                    InitiativeSide,
                    InspirationMax,
                    InspirationStart,
                    OpeningEffectOrNull,
                    FlowMode,
                    RuntimeConfig);
                request.AllyFieldObjects.AddRange(Allies);
                request.EnemyFieldObjects.AddRange(Enemies);
                request.EncounterOwnerOrNull = EncounterOwnerOrNull;
                request.SetSkillAcquisitionRecipient(_sourceRequest.SkillAcquisitionRecipientCharacterId);
                for (int i = 0; i < Enemies.Length; i++)
                {
                    if (_sourceRequest.TryGetEnemySourceSnapshot(Enemies[i], out EnemySourceSnapshot source))
                        request.SetEnemySourceSnapshot(Enemies[i], source);
                    if (_sourceRequest.TryGetEnemyBehaviorSnapshot(Enemies[i], out EnemyCombatBehaviorSnapshot behavior))
                        request.SetEnemyBehaviorSnapshot(Enemies[i], behavior);
                }
                for (int i = 0; i < Allies.Length; i++)
                {
                    GameObject ally = Allies[i];
                    if (_sourceRequest.TryGetAllyCharacterId(ally, out string characterId))
                        request.BindAllyCharacter(ally, characterId);
                    if (_sourceRequest.TryGetAllyLoadoutSnapshot(ally, out CombatSkillLoadoutSnapshot snapshot))
                        request.SetAllyLoadoutSnapshot(ally, snapshot);
                }
                return request;
            }
        }

        private void HandleCombatPhaseChanged(Phase previous, Phase next)
        {
            SynchronizeGlobalCombatState(next);
        }

        private void SynchronizeGlobalCombatState(Phase phase)
        {
            TrySynchronizeGlobalCombatState(phase);
        }

        private bool TrySynchronizeGlobalCombatState(Phase phase)
        {
            GameStateMachine stateMachine = GameStateMachine.Instance;
            if (stateMachine == null)
            {
                if (!_missingGameStateMachineWarned)
                {
                    _missingGameStateMachineWarned = true;
                    Debug.LogWarning("[CombatEntryPoint] GameStateMachine is missing. Combat started, but exploration input/UI state cannot be locked through GameState.", this);
                }

                return false;
            }

            GameFlowController flow = GameFlowController.Instance;
            if (flow == null)
            {
                if (!_missingGameFlowControllerWarned)
                {
                    _missingGameFlowControllerWarned = true;
                    Debug.LogWarning("[CombatEntryPoint] GameFlowController is missing. Production global combat state cannot be synchronized.", this);
                }

                return false;
            }

            if (phase == Phase.Planning || phase == Phase.Standoff)
            {
                flow.EnterCombatPlanning();
                return stateMachine.Is(GameState.CombatPlanning);
            }
            else if (phase == Phase.Resolution || phase == Phase.EndTurn ||
                     phase == Phase.AttackDeclaration || phase == Phase.Approach || phase == Phase.Clash ||
                     phase == Phase.ApplyOutcome || phase == Phase.ChainDecision || phase == Phase.Chain)
            {
                flow.EnterCombatResolving();
                return stateMachine.Is(GameState.CombatResolving);
            }

            return true;
        }

        private void WarnDuplicateStartBlocked(CombatStartRequest request, int requestedAllies, int requestedEnemies)
        {
            if (_duplicateStartWarned)
                return;

            _duplicateStartWarned = true;
            Debug.LogWarning(
                $"[CombatEntryPoint] Duplicate or invalid combat start blocked. " +
                $"starting={_startingCombat}, activeSession={ActiveSession != null}, " +
                $"activeStateMachine={ActiveStateMachine != null}, " +
                $"gameState={(GameStateMachine.Instance != null ? GameStateMachine.Instance.Current.ToString() : "<missing>")}, " +
                $"reason={(request != null ? request.Reason.ToString() : "<null request>")}, " +
                $"requestedAllies={requestedAllies}, requestedEnemies={requestedEnemies}",
                this
            );
        }

        private void FinishCombat(CombatEndReason reason)
        {
            if (_endedRaised)
                return;

            _endedRaised = true;

            CombatSession endingSession = ActiveSession;
            CombatStateMachine endingStateMachine = ActiveStateMachine;
            endingSession?.DisposeUltimateRuntime();

            if (endingStateMachine != null)
                endingStateMachine.OnPhaseChanged -= HandleCombatPhaseChanged;

            if (director != null && endingStateMachine != null)
            {
                endingStateMachine.OnRequireResolutionPlay -= director.PlayResolution;
                endingStateMachine.OnRequireApproachPlay -= director.PlayApproach;
            }

            if (endingSession != null && endingSession.FlowMode == CombatFlowMode.StandoffClashChain)
            {
                _finalEnemyCommandController?.Unbind();
                _finalEnemyCommandController = null;
                director?.UnbindFinalExchange();
            }

            if (flowOrchestrator != null)
                flowOrchestrator.BindSession(null);

            if (reason == CombatEndReason.None)
                reason = CombatEndEvaluator.Evaluate(endingSession);

            CombatResult result = CombatResultBuilder.Build(endingSession, reason);
            bool canonicalWorldOwner = CombatWorldLifecycleAdapter.OwnsSession(this, endingSession);
            if (!canonicalWorldOwner)
                ApplyCombatOutcomeToField(endingSession);

            if (endingSession != null && result.CompletionId != endingSession.CompletionId)
            {
                Debug.LogError(
                    $"[CombatEntryPoint] CombatResult completion identity mismatch. " +
                    $"session={endingSession.CompletionId}, result={result.CompletionId ?? "<missing>"}.",
                    this);
            }

            // Completion observers receive a finalized snapshot, never an ended session
            // that still appears active through the production entry boundary.
            ActiveSession = null;
            ActiveStateMachine = null;
            _startingCombat = false;

            try
            {
                EnemySkillAcquisitionIntegration.ProcessCompletion(result, skillDefinitions, this);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[CombatEntryPoint] Skill acquisition failed for completion '{result.CompletionId}'; " +
                    $"completion observers will still run. {exception}", this);
            }

            RaiseCombatEnded(result);
        }

        private void RaiseCombatEnded(CombatResult result)
        {
            Action<CombatResult> handlers = OnCombatEnded;
            if (handlers == null)
                return;

            Delegate[] invocationList = handlers.GetInvocationList();
            for (int i = 0; i < invocationList.Length; i++)
            {
                try
                {
                    ((Action<CombatResult>)invocationList[i]).Invoke(result);
                }
                catch (Exception exception)
                {
                    Debug.LogError(
                        $"[CombatEntryPoint] OnCombatEnded subscriber failed. " +
                        $"completionId={result?.CompletionId ?? "<missing>"}, subscriber={invocationList[i].Method.DeclaringType?.FullName}.{invocationList[i].Method.Name}, exception={exception}",
                        this);
                }
            }
        }

#if UNITY_EDITOR
        private void ForceFinishCombat(CombatEndReason reason)
        {
            if (ActiveStateMachine == null)
                return;

            ActiveStateMachine.ForceExit(reason);
            FinishCombat(reason);
        }
#endif

        private void ApplyCombatOutcomeToField(CombatSession session)
        {
            if (session == null)
                return;

            for (int i = 0; i < session.Enemies.Count; i++)
            {
                ICombatant combatant = session.Enemies[i];
                if (combatant == null)
                    continue;

                FieldCombatantAdapter adapter = combatant as FieldCombatantAdapter;
                if (adapter == null)
                    continue;

                adapter.ApplyRuntimeHpToField();
                if (combatant.HP > 0)
                    continue;

                GameObject fieldObject = adapter.FieldObject;
                if (fieldObject == null)
                    continue;

                if (destroyDefeatedEnemies)
                    Destroy(fieldObject);
                else if (deactivateDefeatedEnemies)
                    fieldObject.SetActive(false);
            }

            for (int i = 0; i < session.Allies.Count; i++)
            {
                if (session.Allies[i] is FieldCombatantAdapter adapter)
                    adapter.ApplyRuntimeHpToField();
            }
        }
    }
}

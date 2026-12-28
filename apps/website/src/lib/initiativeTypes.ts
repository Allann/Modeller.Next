// The response types come from the API's OpenAPI document (see ./contract); run
// `npm run generate:contract` when the API changes. This file only adds what is not on the wire:
// names for the permitted values, labels, and the phase and structured-field logic.
import type {
  GateCheckResultDto,
  GateEvaluationDto,
  InitiativeSessionDto,
  ParticipantDto,
  QuestionDto,
  SelectedInterventionDto,
} from './contract/initiativeContract.generated';

export type * from './contract/initiativeContract.generated';

export type ParticipantRole = ParticipantDto['role'];
export type InitiativeField = QuestionDto['field'];
export type InterventionType = SelectedInterventionDto['type'];
export type GateKind = GateEvaluationDto['kind'];
export type GateCheck = GateCheckResultDto['check'];

export type DiscoveryPhase = 'Discover' | 'Frame';

// Mirrors Modeller.Initiative.InitiativeFields.PhaseOf (src/Modeller.Initiative/Phases.cs).
export const PHASE_OF_FIELD: Record<InitiativeField, DiscoveryPhase> = {
  ProblemStatement: 'Discover',
  PainPoints: 'Discover',
  AffectedUsers: 'Discover',
  Outcomes: 'Frame',
  SuccessCriteria: 'Frame',
  NonGoals: 'Frame',
  Constraints: 'Frame',
  Assumptions: 'Frame',
  OpenQuestions: 'Frame',
  Risks: 'Frame',
};

export const ALL_FIELDS: InitiativeField[] = [
  'ProblemStatement',
  'PainPoints',
  'AffectedUsers',
  'Outcomes',
  'SuccessCriteria',
  'NonGoals',
  'Constraints',
  'Assumptions',
  'OpenQuestions',
  'Risks',
];

export const INITIATIVE_FIELD_LABELS: Record<InitiativeField, string> = {
  ProblemStatement: 'Problem statement',
  AffectedUsers: 'Affected users',
  PainPoints: 'Pain points',
  Outcomes: 'Outcomes',
  SuccessCriteria: 'Success criteria',
  NonGoals: 'Non-goals',
  Constraints: 'Constraints',
  Assumptions: 'Assumptions',
  OpenQuestions: 'Open questions',
  Risks: 'Risks',
};

export const ALL_INTERVENTION_TYPES: InterventionType[] = [
  'Process',
  'People',
  'Organisation',
  'Policy',
  'Information',
  'Technology',
  'Experiment',
  'NoAction',
];

export const GATE_CHECK_LABELS: Record<GateCheck, string> = {
  OriginalChangeRequestCaptured: 'Original change request captured',
  ProblemStatementDescribesBusinessProblem: 'Problem statement describes the business problem',
  AffectedUsersNamed: 'Affected users named',
  PainPointsAreConcrete: 'Pain points are concrete',
  OutcomesAreObservable: 'Outcomes are observable',
  SuccessCriteriaAreUnderstandable: 'Success criteria are understandable',
  NonGoalsAreListed: 'Non-goals are listed',
  ConstraintsAreListed: 'Constraints are listed',
  AssumptionsAreListed: 'Assumptions are listed',
  OpenQuestionsAreListed: 'Open questions are listed',
  RisksAreListed: 'Risks are listed',
  NoUnresolvedSolutionLedLanguage: 'No unresolved solution-led language',
  SelectedTechnologyInterventionsHaveRationale: 'Selected technology interventions have a rationale',
  NoActionWasConsidered: 'No action was considered',
};

export const CHECKS_BY_GATE: Record<GateKind, GateCheck[]> = {
  Discovery: [
    'OriginalChangeRequestCaptured',
    'ProblemStatementDescribesBusinessProblem',
    'AffectedUsersNamed',
    'PainPointsAreConcrete',
    'OutcomesAreObservable',
    'SuccessCriteriaAreUnderstandable',
    'NonGoalsAreListed',
    'ConstraintsAreListed',
    'AssumptionsAreListed',
    'OpenQuestionsAreListed',
    'RisksAreListed',
    'NoUnresolvedSolutionLedLanguage',
  ],
  Shape: ['SelectedTechnologyInterventionsHaveRationale', 'NoActionWasConsidered'],
};

export type InitiativePhase = 'Discover' | 'Frame' | 'Shape' | 'Design';

function hasReachedShape(session: InitiativeSessionDto): boolean {
  return session.selectedInterventions.length > 0 || session.latestShapeGateEvaluation !== null;
}

/** Either a question targeting a Frame-phase field, or a recorded Discovery Gate evaluation, is
 * evidence Frame has been reached: Discovery Gate sits at the Frame -> Shape boundary (see
 * Phases.cs's own remarks), so its mere existence means the Initiative reached the end of Frame
 * even if every Frame-field question was later withdrawn or never asked. */
function hasReachedFrame(session: InitiativeSessionDto): boolean {
  return session.questions.some((q) => PHASE_OF_FIELD[q.field] === 'Frame') || session.latestDiscoveryGateEvaluation !== null;
}

/** Which of the four phases the Initiative is currently in — derived from what's actually happened. */
export function currentPhase(session: InitiativeSessionDto): InitiativePhase {
  if (session.finalization) return 'Design';
  if (hasReachedShape(session)) return 'Shape';
  return hasReachedFrame(session) ? 'Frame' : 'Discover';
}

/** Groups accepted responses by the field their originating question targeted — mirrors
 * InitiativeSession.BuildStructuredFields (src/Modeller.Initiative/Initiative.cs); the API returns
 * the raw questions/responses, not the pre-built structured record, so this is computed client-side. */
export function buildStructuredFields(session: InitiativeSessionDto): Record<InitiativeField, string[]> {
  const byField = Object.fromEntries(ALL_FIELDS.map((field) => [field, [] as string[]])) as Record<
    InitiativeField,
    string[]
  >;
  const questionById = new Map(session.questions.map((q) => [q.id, q]));
  for (const response of session.responses) {
    if (response.status !== 'Accepted') continue;
    const question = questionById.get(response.questionId);
    if (!question) continue;
    byField[question.field].push(response.text);
  }
  return byField;
}

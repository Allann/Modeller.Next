import * as z from 'zod/mini';
import {
  agentAdvisorStatusResponseSchema,
  agentInterventionSuggestionsResponseSchema,
  createInitiativeResponseDtoSchema,
  initiativeErrorResponseSchema,
  initiativeSessionDtoSchema,
} from './contract/initiativeContract.generated';
import type { GateCheckResultDto, GateKind, InitiativeErrorResponse, InitiativeField, InterventionType } from './initiativeTypes';
import { analyticsId, isInternalVisitor } from './productAnalytics';

// next.config.mjs resolves this for every Next build (and keeps the CSP's connect-src in step with
// it), so the fallback only applies outside a Next build — it matches Modeller.Api's own PORT
// default (src/Modeller.Api/Program.cs) for a locally running API.
const API_BASE_URL = process.env.NEXT_PUBLIC_MODELLER_API_URL ?? 'http://localhost:8080';

// Issue #146: every request against a specific session now carries this header — the server judges
// the caller's role from it, never from a client-supplied role string. Mirrors how the unrelated
// Agent API key already travels as a header (X-Agent-Api-Key), but this one is per-participant.
const CREDENTIAL_HEADER = 'X-Initiative-Credential';

// Zod can compile a validator with `new Function`, which this site's Content-Security-Policy blocks.
z.config({ jitless: true });

export class InitiativeApiError extends Error {
  constructor(
    public readonly status: number,
    public readonly body: InitiativeErrorResponse,
  ) {
    super(body.message);
  }
}

/** Checks a response body against the API contract. A body with a different shape (for example when
 * the website and the API are not the same version) becomes a clear error here, not a wrong page
 * or a crash later. The log gives only the location of each problem, never the session's content. */
function parseBody<T extends z.ZodMiniType>(schema: T, response: Response, body: unknown): z.infer<T> {
  const parsed = schema.safeParse(body);
  if (parsed.success) return parsed.data;
  console.error(
    'Unexpected Modeller API response.',
    response.status,
    parsed.error.issues.map((issue) => `${issue.path.join('.') || '(body)'}: ${issue.code}`),
  );
  throw new InitiativeApiError(response.status, {
    code: 'website.response.unexpected',
    message: response.ok
      ? 'The Modeller API sent an answer that this page cannot read. Reload the page. If this continues, the website and the API are possibly not the same version.'
      : `The Modeller API could not complete this request (HTTP ${response.status}). Try again.`,
  });
}

async function send<T extends z.ZodMiniType>(schema: T, path: string, init?: RequestInit): Promise<z.infer<T>> {
  const response = await fetch(`${API_BASE_URL}${path}`, {
    ...init,
    headers: {
      'Content-Type': 'application/json',
      'X-Analytics-Id': analyticsId(),
      'X-Modeller-Internal': isInternalVisitor() ? '1' : '0',
      ...init?.headers,
    },
  });
  // Not every answer has a JSON body: a proxy error page does not, and a rate-limit answer is empty.
  const body: unknown = await response.json().catch(() => undefined);
  if (!response.ok) throw new InitiativeApiError(response.status, parseBody(initiativeErrorResponseSchema, response, body));
  return parseBody(schema, response, body);
}

function headersFor(credential: string, apiKey?: string): HeadersInit {
  return {
    [CREDENTIAL_HEADER]: credential,
    ...(apiKey ? { 'X-Agent-Api-Key': apiKey } : {}),
  };
}

/** Every POST on a session answers with the updated session. */
const post = (path: string, credential: string, body?: unknown, apiKey?: string) =>
  send(initiativeSessionDtoSchema, path, {
    method: 'POST',
    body: body === undefined ? undefined : JSON.stringify(body),
    headers: headersFor(credential, apiKey),
  });

export const initiativeApi = {
  getAgentStatus: () => send(agentAdvisorStatusResponseSchema, '/v1/initiative/agent-status'),

  create: (originalChangeRequest: string, facilitatorName: string, domainExpertName: string) =>
    send(createInitiativeResponseDtoSchema, '/v1/initiative', {
      method: 'POST',
      body: JSON.stringify({ originalChangeRequest, facilitatorName, domainExpertName }),
    }),

  get: (id: string, credential: string) =>
    send(initiativeSessionDtoSchema, `/v1/initiative/${id}`, { headers: headersFor(credential) }),

  proposeQuestion: (id: string, credential: string, field: string, text: string | null, apiKey?: string) =>
    post(`/v1/initiative/${id}/questions`, credential, { field, text }, apiKey),

  sendQuestion: (id: string, credential: string, questionId: string) =>
    post(`/v1/initiative/${id}/questions/${questionId}/send`, credential),

  rejectQuestion: (id: string, credential: string, questionId: string) =>
    post(`/v1/initiative/${id}/questions/${questionId}/reject`, credential),

  submitResponse: (id: string, credential: string, questionId: string, text: string) =>
    post(`/v1/initiative/${id}/questions/${questionId}/responses`, credential, { text }),

  acceptResponse: (id: string, credential: string, responseId: string) =>
    post(`/v1/initiative/${id}/responses/${responseId}/accept`, credential),

  getInterventionSuggestions: (id: string, credential: string, apiKey: string) =>
    send(agentInterventionSuggestionsResponseSchema, `/v1/initiative/${id}/interventions/suggestions`, { headers: headersFor(credential, apiKey) }),

  selectIntervention: (id: string, credential: string, type: InterventionType, description: string, rationale: string, continuesToDesignWorkspace: boolean) =>
    post(`/v1/initiative/${id}/interventions`, credential, { type, description, rationale, continuesToDesignWorkspace }),

  withdrawIntervention: (id: string, credential: string, interventionId: string) =>
    post(`/v1/initiative/${id}/interventions/${interventionId}/withdraw`, credential),

  linkDesignWorkspace: (id: string, credential: string, interventionId: string, reference: string) =>
    post(`/v1/initiative/${id}/interventions/${interventionId}/design-workspace`, credential, { reference }),

  /** `recommendedQuestion` is only read with `manualResults` — the in-browser local model sends both. */
  recordGateEvaluation: (
    id: string,
    credential: string,
    kind: GateKind,
    manualResults: GateCheckResultDto[] | null,
    apiKey?: string,
    recommendedQuestion?: { text: string; field: InitiativeField } | null,
  ) =>
    post(`/v1/initiative/${id}/gate-evaluations`, credential, { kind, manualResults, recommendedQuestion: recommendedQuestion ?? null }, apiKey),

  dismissGateFinding: (id: string, credential: string, kind: GateKind, check: string, reason: string | null) =>
    post(`/v1/initiative/${id}/gate-evaluations/${kind}/dismiss`, credential, { check, reason }),

  finalize: (id: string, credential: string, reason: string | null) =>
    post(`/v1/initiative/${id}/finalize`, credential, { reason }),

  reopen: (id: string, credential: string) => post(`/v1/initiative/${id}/reopen`, credential),
};

export { API_BASE_URL };

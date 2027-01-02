import { HttpClient, HttpErrorResponse, HttpHeaders, HttpResponse } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { Observable, catchError, map, of, throwError } from 'rxjs';
import { ClinicApiV1Service } from './generated/clinic-api';
import type {
  AcceptInvitationRequest,
  AccountActionResponse,
  AssistantResponse,
  BookingArchiveStartResponse,
  BookingListItemResponse,
  BookingResponse,
  DoctorResponse,
  GetBookingsArchiveJobsParams,
  GetBookingsParams,
  GetOutboxDeadLettersParams,
  GetPaymentsCancellationIntentsParams,
  GetPaymentsParams,
  GetPaymentsWebhooksDeadLettersParams,
  GetSlotsParams,
  GetStaffAccountsParams,
  GetStaffInvitationsParams,
  GetStaffSlotsParams,
  GetWaitlistParams,
  InviteStaffRequest,
  PaymentRefundRequest,
  SlotRequest,
  StaffAccountResponse,
  UpdateStaffAccountRequest,
  PagedResponseOfBookingArchiveJobResponse,
  PagedResponseOfBookingListItemResponse,
  PagedResponseOfDeadLetterResponse,
  PagedResponseOfPaymentCancellationIntentResponse,
  PagedResponseOfPaymentResponse,
  PagedResponseOfPaymentWebhookDeadLetterResponse,
  PagedResponseOfSlotListItemResponse,
  PagedResponseOfSlotResponse,
  PagedResponseOfStaffAccountResponse,
  PagedResponseOfStaffInvitationResponse,
  PagedResponseOfWaitlistResponse,
  ForgotPasswordRequest,
  PatientResponse,
  PaymentResponse,
  ProblemDetails,
  ResetPasswordRequest,
  ResendVerificationRequest,
  ServiceResponse,
  SignupRequest,
  SlotResponse,
  StaffInvitationResponse,
  VerifyEmailRequest,
} from './generated/models';

export { API_BASE_URL } from './api-base-url';

export interface PageQuery {
  page?: number;
  pageSize?: number;
}

export interface SlotSearchQuery extends PageQuery {
  date: string;
  doctorId?: string;
  minVersion?: number;
  ifNoneMatch?: string;
}

export interface SlotSearchResult {
  notModified: boolean;
  items: SlotResponse[];
  page: number | string;
  pageSize: number | string;
  total: number | string;
  etag: string | null;
  version: number | null;
  cacheStatus: string | null;
}

export interface ApiProblem extends ProblemDetails {
  errors?: Record<string, string[]>;
}

export type ApiErrorKind = 'http' | 'network' | 'version-retracted';

export interface ApiVersionNotice {
  deprecation: string | null;
  sunset: Date | null;
  sunsetHeader: string | null;
  retired: boolean;
}

export class ApiError extends Error {
  readonly kind: ApiErrorKind;
  readonly status: number;
  readonly code: string;
  readonly title: string;
  readonly detail: string | null;
  readonly problem: ApiProblem | null;
  readonly retryAfterSeconds: number | null;

  constructor(
    kind: ApiErrorKind,
    status: number,
    code: string,
    title: string,
    detail: string | null,
    problem: ApiProblem | null,
    retryAfterSeconds: number | null,
  ) {
    super(detail ?? title);
    this.name = 'ApiError';
    this.kind = kind;
    this.status = status;
    this.code = code;
    this.title = title;
    this.detail = detail;
    this.problem = problem;
    this.retryAfterSeconds = retryAfterSeconds;
  }

  get retryable(): boolean {
    return this.kind === 'network' || this.status === 429 || this.status >= 500;
  }
}

export function parseRetryAfter(value: string | null, nowMs = Date.now()): number | null {
  if (!value) return null;
  const trimmed = value.trim();
  if (/^\d+$/.test(trimmed)) return Number(trimmed);
  const dateMs = Date.parse(trimmed);
  if (Number.isNaN(dateMs)) return null;
  return Math.max(0, Math.ceil((dateMs - nowMs) / 1000));
}

function asProblem(value: unknown): ApiProblem | null {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) return null;
  const candidate = value as Partial<ApiProblem>;
  if (
    typeof candidate.title !== 'string' &&
    typeof candidate.detail !== 'string' &&
    typeof candidate.code !== 'string' &&
    typeof candidate.status !== 'number'
  ) {
    return null;
  }
  return candidate as ApiProblem;
}

function safeTextDetail(value: unknown): string | null {
  if (typeof value !== 'string') return null;
  const trimmed = value.trim();
  // Upstream gateways can return HTML error pages; never surface markup as user-facing detail.
  if (!trimmed || trimmed.startsWith('<')) return null;
  return trimmed;
}

function problemCode(problem: ApiProblem | null): string | null {
  if (typeof problem?.code === 'string' && problem.code.trim()) return problem.code;
  if (typeof problem?.title === 'string' && problem.title.trim()) {
    return problem.title
      .trim()
      .toLowerCase()
      .replace(/[^a-z0-9]+/g, '_');
  }
  return null;
}

const RETRACTED_CODES = new Set([
  'version_retracted',
  'version_retired',
  'api_version_retracted',
  'api_version_retired',
]);

export function toApiError(error: unknown): ApiError {
  if (error instanceof ApiError) return error;
  if (!(error instanceof HttpErrorResponse)) {
    return new ApiError(
      'network',
      0,
      'network_error',
      'Network error',
      error instanceof Error ? error.message : null,
      null,
      null,
    );
  }

  const problem = asProblem(error.error);
  const code =
    problemCode(problem) ?? (error.status === 0 ? 'network_error' : `http_${error.status}`);
  const kind: ApiErrorKind =
    error.status === 0
      ? 'network'
      : error.status === 410 || RETRACTED_CODES.has(code)
        ? 'version-retracted'
        : 'http';
  const title =
    problem?.title ?? (error.status === 0 ? 'Network error' : error.statusText || 'Request failed');
  const detail = safeTextDetail(problem?.detail) ?? safeTextDetail(error.error);

  return new ApiError(
    kind,
    error.status,
    code,
    title,
    detail,
    problem,
    parseRetryAfter(error.headers.get('Retry-After')),
  );
}

function parseOptionalCount(value: string | null): number | null {
  if (!value) return null;
  const trimmed = value.trim();
  return /^\d+$/.test(trimmed) ? Number(trimmed) : null;
}

/**
 * Thin application facade over the orval-generated ClinicApiV1Service.
 * Adds only response-header handling, slot 304/stale-version logic and ProblemDetails normalization.
 */
@Injectable({ providedIn: 'root' })
export class ClinicApi {
  private readonly generated = inject(ClinicApiV1Service);
  private readonly http = inject(HttpClient);
  private readonly acceptJson = new HttpHeaders({ Accept: 'application/json' });

  readonly versionNotice = signal<ApiVersionNotice | null>(null);

  signup(request: SignupRequest): Observable<AccountActionResponse> {
    return this.responseBody(this.generated.postAuthSignup(request, this.responseOptions()));
  }

  verifyEmail(token: string): Observable<void> {
    return this.responseVoid(
      this.generated.postAuthVerifyEmail(
        { token } satisfies VerifyEmailRequest,
        this.responseOptions(),
      ),
    );
  }

  resendVerification(email: string): Observable<AccountActionResponse> {
    return this.responseBody(
      this.generated.postAuthResendVerification(
        { email } satisfies ResendVerificationRequest,
        this.responseOptions(),
      ),
    );
  }

  forgotPassword(email: string): Observable<AccountActionResponse> {
    return this.responseBody(
      this.generated.postAuthForgotPassword(
        { email } satisfies ForgotPasswordRequest,
        this.responseOptions(),
      ),
    );
  }

  resetPassword(token: string, newPassword: string): Observable<void> {
    return this.responseVoid(
      this.generated.postAuthResetPassword(
        { token, newPassword } satisfies ResetPasswordRequest,
        this.responseOptions(),
      ),
    );
  }

  getDoctors(): Observable<DoctorResponse[]> {
    return this.responseBody(
      this.generated.getDoctors({ headers: this.acceptJson, observe: 'response' }),
    );
  }

  getServices(): Observable<ServiceResponse[]> {
    return this.responseBody(
      this.generated.getServices({ headers: this.acceptJson, observe: 'response' }),
    );
  }

  getMyProfile(): Observable<PatientResponse> {
    return this.responseBody(
      this.generated.getPatientsMe({ headers: this.acceptJson, observe: 'response' }),
    );
  }

  searchSlots(query: SlotSearchQuery): Observable<SlotSearchResult> {
    const params: GetSlotsParams = {
      date: query.date,
      ...(query.doctorId !== undefined ? { doctorId: query.doctorId } : {}),
      ...(query.page !== undefined ? { page: query.page } : {}),
      ...(query.pageSize !== undefined ? { pageSize: query.pageSize } : {}),
      ...(query.minVersion !== undefined ? { minVersion: query.minVersion } : {}),
    };
    let headers = this.acceptJson;
    if (query.ifNoneMatch) headers = headers.set('If-None-Match', query.ifNoneMatch);

    return this.generated.getSlots(params, { headers, observe: 'response' }).pipe(
      map((response) => this.toSlotResult(response, query)),
      catchError((error: unknown) => {
        if (error instanceof HttpErrorResponse && error.status === 304) {
          this.observeVersion(error.headers);
          return of(this.notModifiedResult(query, error.headers));
        }
        return this.fail(error);
      }),
    );
  }

  listBookings(query: PageQuery = {}): Observable<PagedResponseOfBookingListItemResponse> {
    return this.responseBody(
      this.generated.getBookings(query as GetBookingsParams, this.responseOptions()),
    );
  }

  listWaitlist(query: PageQuery = {}): Observable<PagedResponseOfWaitlistResponse> {
    return this.responseBody(
      this.generated.getWaitlist(query as GetWaitlistParams, this.responseOptions()),
    );
  }

  listPayments(query: PageQuery = {}): Observable<PagedResponseOfPaymentResponse> {
    return this.responseBody(
      this.generated.getPayments(query as GetPaymentsParams, this.responseOptions()),
    );
  }

  createBooking(slotId: string, patientId: string, idempotencyKey: string): Observable<BookingResponse> {
    return this.responseBody(
      this.generated.postBookings(
        { slotId, patientId },
        {
          headers: this.acceptJson.set('Idempotency-Key', idempotencyKey),
          observe: 'response',
        },
      ),
    );
  }

  getBooking(id: string): Observable<BookingResponse> {
    return this.responseBody(this.generated.getBookingsById(id, this.responseOptions()));
  }

  cancelBooking(id: string): Observable<void> {
    return this.responseVoid(this.generated.deleteBookingsById(id, this.responseOptions()));
  }

  joinWaitlist(patientId: string, doctorId: string): Observable<void> {
    return this.responseVoid(
      this.generated.postWaitlist({ patientId, doctorId }, this.responseOptions()),
    );
  }

  createPaymentCheckout(bookingId: string, idempotencyKey: string): Observable<PaymentResponse> {
    return this.responseBody(
      this.generated.postPaymentsCheckout(
        { bookingId },
        {
          headers: this.acceptJson.set('Idempotency-Key', idempotencyKey),
          observe: 'response',
        },
      ),
    );
  }

  getPayment(id: string): Observable<PaymentResponse> {
    return this.responseBody(this.generated.getPaymentsById(id, this.responseOptions()));
  }

  confirmPayment(id: string): Observable<PaymentResponse> {
    return this.responseBody(
      this.generated.postPaymentsByIdConfirm(id, this.responseOptions()),
    );
  }

  deleteMyAccount(): Observable<void> {
    return this.responseVoid(this.generated.deletePatientsMe(this.responseOptions()));
  }

  exportMyData(): Observable<Blob> {
    return this.http
      .get('/v1/patients/me/export', { responseType: 'blob' })
      .pipe(catchError((error: unknown) => this.fail(error)));
  }

  sendAssistantMessage(message: string): Observable<AssistantResponse> {
    return this.responseBody(
      this.generated.postAssistantMessages({ message }, this.responseOptions()),
    );
  }

  acceptInvitation(token: string, name: string, password: string): Observable<AccountActionResponse> {
    return this.responseBody(
      this.generated.postAuthAcceptInvite(
        { token, name, password } satisfies AcceptInvitationRequest,
        this.responseOptions(),
      ),
    );
  }

  listStaffInvitations(query: PageQuery = {}): Observable<PagedResponseOfStaffInvitationResponse> {
    return this.responseBody(
      this.generated.getStaffInvitations(query as GetStaffInvitationsParams, this.responseOptions()),
    );
  }

  inviteStaff(email: string, role: string): Observable<StaffInvitationResponse> {
    return this.responseBody(
      this.generated.postStaffInvitations(
        { email, role } satisfies InviteStaffRequest,
        this.responseOptions(),
      ),
    );
  }

  resendStaffInvitation(id: string): Observable<StaffInvitationResponse> {
    return this.responseBody(
      this.generated.postStaffInvitationsByIdResend(id, this.responseOptions()),
    );
  }

  revokeStaffInvitation(id: string): Observable<void> {
    return this.responseVoid(this.generated.deleteStaffInvitationsById(id, this.responseOptions()));
  }

  listStaffAccounts(query: PageQuery = {}): Observable<PagedResponseOfStaffAccountResponse> {
    return this.responseBody(
      this.generated.getStaffAccounts(query as GetStaffAccountsParams, this.responseOptions()),
    );
  }

  updateStaffAccount(
    id: string,
    update: Partial<Pick<UpdateStaffAccountRequest, 'role' | 'active'>>,
  ): Observable<StaffAccountResponse> {
    return this.responseBody(
      this.generated.patchStaffAccountsById(
        id,
        {
          role: update.role ?? null,
          active: update.active ?? null,
        } satisfies UpdateStaffAccountRequest,
        this.responseOptions(),
      ),
    );
  }

  revokeStaffSessions(id: string): Observable<void> {
    return this.responseVoid(
      this.generated.postStaffAccountsByIdRevokeSessions(id, this.responseOptions()),
    );
  }

  createSlot(doctorId: string, startsAtUtc: string): Observable<SlotResponse> {
    return this.responseBody(
      this.generated.postSlots({ doctorId, startsAtUtc } satisfies SlotRequest, this.responseOptions()),
    );
  }

  deleteSlot(id: string): Observable<void> {
    return this.responseVoid(this.generated.deleteSlotsById(id, this.responseOptions()));
  }

  startBookingArchive(): Observable<BookingArchiveStartResponse> {
    return this.responseBody(this.generated.postBookingsArchive(this.responseOptions()));
  }

  replayOutboxDeadLetter(id: string): Observable<void> {
    return this.responseVoid(
      this.generated.postOutboxDeadLettersByIdReplay(id, this.responseOptions()),
    );
  }

  replayPaymentWebhookDeadLetter(id: string): Observable<void> {
    return this.responseVoid(
      this.generated.postPaymentsWebhooksDeadLettersByIdReplay(id, this.responseOptions()),
    );
  }

  replayCancellationIntent(id: string): Observable<void> {
    return this.responseVoid(
      this.generated.postPaymentsCancellationIntentsByIdReplay(id, this.responseOptions()),
    );
  }

  refundPayment(id: string, amountCentavos: number): Observable<PaymentResponse> {
    return this.responseBody(
      this.generated.postPaymentsByIdRefunds(
        id,
        { amountCentavos } satisfies PaymentRefundRequest,
        {
          headers: this.acceptJson.set('Idempotency-Key', crypto.randomUUID()),
          observe: 'response',
        },
      ),
    );
  }

  listStaffSlots(query: GetStaffSlotsParams = {}): Observable<PagedResponseOfSlotListItemResponse> {
    return this.responseBody(
      this.generated.getStaffSlots(query, this.responseOptions()),
    );
  }

  listBookingArchiveJobs(
    query: PageQuery = {},
  ): Observable<PagedResponseOfBookingArchiveJobResponse> {
    return this.responseBody(
      this.generated.getBookingsArchiveJobs(
        query as GetBookingsArchiveJobsParams,
        this.responseOptions(),
      ),
    );
  }

  listOutboxDeadLetters(query: PageQuery = {}): Observable<PagedResponseOfDeadLetterResponse> {
    return this.responseBody(
      this.generated.getOutboxDeadLetters(
        query as GetOutboxDeadLettersParams,
        this.responseOptions(),
      ),
    );
  }

  listPaymentWebhookDeadLetters(
    query: PageQuery = {},
  ): Observable<PagedResponseOfPaymentWebhookDeadLetterResponse> {
    return this.responseBody(
      this.generated.getPaymentsWebhooksDeadLetters(
        query as GetPaymentsWebhooksDeadLettersParams,
        this.responseOptions(),
      ),
    );
  }

  listPaymentCancellationIntents(
    query: PageQuery = {},
  ): Observable<PagedResponseOfPaymentCancellationIntentResponse> {
    return this.responseBody(
      this.generated.getPaymentsCancellationIntents(
        query as GetPaymentsCancellationIntentsParams,
        this.responseOptions(),
      ),
    );
  }

  private responseOptions() {
    return { headers: this.acceptJson, observe: 'response' } as const;
  }

  private responseBody<T>(request: Observable<HttpResponse<T>>): Observable<T> {
    return request.pipe(
      map((response) => {
        this.observeVersion(response.headers);
        return response.body as T;
      }),
      catchError((error: unknown) => this.fail(error)),
    );
  }

  private responseVoid(request: Observable<HttpResponse<unknown>>): Observable<void> {
    return request.pipe(
      map((response) => {
        this.observeVersion(response.headers);
        return undefined;
      }),
      catchError((error: unknown) => this.fail(error)),
    );
  }

  private toSlotResult(
    response: HttpResponse<PagedResponseOfSlotResponse>,
    query: SlotSearchQuery,
  ): SlotSearchResult {
    this.observeVersion(response.headers);
    const version = parseOptionalCount(response.headers.get('X-Slot-Version'));
    if (query.minVersion !== undefined && version !== null && version < query.minVersion) {
      throw new ApiError(
        'version-retracted',
        200,
        'slot_version_retracted',
        'Slot results are stale',
        `Server returned slot version ${version}, older than required version ${query.minVersion}.`,
        null,
        null,
      );
    }
    const body = response.body;
    return {
      notModified: false,
      items: body?.items ?? [],
      page: body?.page ?? query.page ?? 1,
      pageSize: body?.pageSize ?? query.pageSize ?? 20,
      total: body?.total ?? 0,
      etag: response.headers.get('ETag'),
      version,
      cacheStatus: response.headers.get('X-Cache'),
    };
  }

  private notModifiedResult(query: SlotSearchQuery, headers: HttpHeaders): SlotSearchResult {
    return {
      notModified: true,
      items: [],
      page: query.page ?? 1,
      pageSize: query.pageSize ?? 20,
      total: 0,
      etag: headers.get('ETag'),
      version: parseOptionalCount(headers.get('X-Slot-Version')),
      cacheStatus: headers.get('X-Cache'),
    };
  }

  private fail(error: unknown): Observable<never> {
    const apiError = toApiError(error);
    if (error instanceof HttpErrorResponse) {
      this.observeVersion(error.headers, apiError.kind === 'version-retracted');
    }
    return throwError(() => apiError);
  }

  private observeVersion(headers: HttpHeaders, retired = false): void {
    const deprecation = headers.get('Deprecation');
    const sunsetHeader = headers.get('Sunset');
    if (!deprecation && !sunsetHeader && !retired) return;
    const parsed = sunsetHeader ? new Date(sunsetHeader) : null;
    this.versionNotice.set({
      deprecation,
      sunset: parsed && !Number.isNaN(parsed.getTime()) ? parsed : null,
      sunsetHeader,
      retired,
    });
  }
}

export type { BookingListItemResponse };

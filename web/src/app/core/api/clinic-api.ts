import {
  HttpClient,
  HttpErrorResponse,
  HttpHeaders,
  HttpParams,
  HttpResponse,
} from '@angular/common/http';
import { Injectable, InjectionToken, inject, signal } from '@angular/core';
import { Observable, catchError, map, of, throwError } from 'rxjs';
import type {
  BookingListItemResponse,
  DoctorResponse,
  PagedResponseOfBookingArchiveJobResponse,
  PagedResponseOfBookingListItemResponse,
  PagedResponseOfDeadLetterResponse,
  PagedResponseOfPaymentCancellationIntentResponse,
  PagedResponseOfPaymentResponse,
  PagedResponseOfPaymentWebhookDeadLetterResponse,
  PagedResponseOfSlotListItemResponse,
  PagedResponseOfSlotResponse,
  PagedResponseOfWaitlistResponse,
  PatientResponse,
  ProblemDetails,
  ServiceResponse,
  SlotResponse,
} from './generated/models';
import { API_OPERATIONS } from './generated/operations';

/** Base URL for API calls. Empty string keeps requests same-origin. */
export const API_BASE_URL = new InjectionToken<string>('API_BASE_URL', {
  providedIn: 'root',
  factory: () => '',
});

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
  code?: string | null;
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
  const detail =
    typeof problem?.detail === 'string'
      ? problem.detail
      : typeof error.error === 'string' && error.error.trim()
        ? error.error
        : null;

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

@Injectable({ providedIn: 'root' })
export class ClinicApi {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = inject(API_BASE_URL);
  private readonly acceptJson = new HttpHeaders({ Accept: 'application/json' });

  /** Retired/deprecated API version notice from Deprecation and Sunset response headers. */
  readonly versionNotice = signal<ApiVersionNotice | null>(null);

  getDoctors(): Observable<DoctorResponse[]> {
    return this.getJson<DoctorResponse[]>(API_OPERATIONS.getDoctors);
  }

  getServices(): Observable<ServiceResponse[]> {
    return this.getJson<ServiceResponse[]>(API_OPERATIONS.getServices);
  }

  getMyProfile(): Observable<PatientResponse> {
    return this.getJson<PatientResponse>(API_OPERATIONS.getPatientsMe);
  }

  /**
   * Slot search carries cache/version headers. A conditional request may return 304, and a
   * response older than minVersion is rejected instead of surfacing stale slot data.
   */
  searchSlots(query: SlotSearchQuery): Observable<SlotSearchResult> {
    let params = this.pageParams(query).set('date', query.date);
    if (query.doctorId !== undefined) params = params.set('doctorId', query.doctorId);
    if (query.minVersion !== undefined) params = params.set('minVersion', String(query.minVersion));
    let headers = this.acceptJson;
    if (query.ifNoneMatch) headers = headers.set('If-None-Match', query.ifNoneMatch);

    return this.http
      .get<PagedResponseOfSlotResponse>(this.url(API_OPERATIONS.getSlots.path), {
        params,
        headers,
        observe: 'response',
      })
      .pipe(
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
    return this.getPage<PagedResponseOfBookingListItemResponse>(API_OPERATIONS.getBookings, query);
  }

  listWaitlist(query: PageQuery = {}): Observable<PagedResponseOfWaitlistResponse> {
    return this.getPage<PagedResponseOfWaitlistResponse>(API_OPERATIONS.getWaitlist, query);
  }

  listPayments(query: PageQuery = {}): Observable<PagedResponseOfPaymentResponse> {
    return this.getPage<PagedResponseOfPaymentResponse>(API_OPERATIONS.getPayments, query);
  }

  listStaffSlots(query: PageQuery = {}): Observable<PagedResponseOfSlotListItemResponse> {
    return this.getPage<PagedResponseOfSlotListItemResponse>(API_OPERATIONS.getStaffSlots, query);
  }

  listBookingArchiveJobs(
    query: PageQuery = {},
  ): Observable<PagedResponseOfBookingArchiveJobResponse> {
    return this.getPage<PagedResponseOfBookingArchiveJobResponse>(
      API_OPERATIONS.getBookingsArchiveJobs,
      query,
    );
  }

  listOutboxDeadLetters(query: PageQuery = {}): Observable<PagedResponseOfDeadLetterResponse> {
    return this.getPage<PagedResponseOfDeadLetterResponse>(
      API_OPERATIONS.getOutboxDeadLetters,
      query,
    );
  }

  listPaymentWebhookDeadLetters(
    query: PageQuery = {},
  ): Observable<PagedResponseOfPaymentWebhookDeadLetterResponse> {
    return this.getPage<PagedResponseOfPaymentWebhookDeadLetterResponse>(
      API_OPERATIONS.getPaymentsWebhooksDeadLetters,
      query,
    );
  }

  listPaymentCancellationIntents(
    query: PageQuery = {},
  ): Observable<PagedResponseOfPaymentCancellationIntentResponse> {
    return this.getPage<PagedResponseOfPaymentCancellationIntentResponse>(
      API_OPERATIONS.getPaymentsCancellationIntents,
      query,
    );
  }

  private url(path: string): string {
    return `${this.baseUrl.replace(/\/$/, '')}${path}`;
  }

  private pageParams(query: PageQuery): HttpParams {
    let params = new HttpParams();
    if (query.page !== undefined) params = params.set('page', String(query.page));
    if (query.pageSize !== undefined) params = params.set('pageSize', String(query.pageSize));
    return params;
  }

  private getJson<T>(operation: { readonly path: string }): Observable<T> {
    return this.http
      .get<T>(this.url(operation.path), { headers: this.acceptJson, observe: 'response' })
      .pipe(
        map((response) => {
          this.observeVersion(response.headers);
          return response.body as T;
        }),
        catchError((error: unknown) => this.fail(error)),
      );
  }

  private getPage<T>(operation: { readonly path: string }, query: PageQuery): Observable<T> {
    return this.http
      .get<T>(this.url(operation.path), {
        params: this.pageParams(query),
        headers: this.acceptJson,
        observe: 'response',
      })
      .pipe(
        map((response) => {
          this.observeVersion(response.headers);
          return response.body as T;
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

/* Generated from docs/openapi/v1.json by web/scripts/generate-api-client.mjs. Do not edit. */

export interface AccountActionResponse {
  status: string;
}

export interface AssistantRequest {
  message: string | null;
}

export interface AssistantResponse {
  reply: string;
  fallback?: boolean;
}

export interface BookingArchiveJobResponse {
  id: string;
  monthStartUtc: string;
  status: string;
  totalRows: number | string;
  movedRows: number | string;
  requestedAtUtc: string;
  startedAtUtc: string | null;
  completedAtUtc: string | null;
  error: string | null;
}

export interface BookingArchiveStartResponse {
  jobs: Array<BookingArchiveJobResponse>;
}

export interface BookingListItemResponse {
  id: string;
  slotId: string;
  patientId: string;
  createdAtUtc: string;
  slotStartsAtUtc: string;
  version: number | string;
}

export interface BookingRequest {
  slotId: string;
  patientId: string;
}

export interface BookingRescheduleRequest {
  slotId: string;
}

export interface BookingResponse {
  id: string;
  slotId: string;
  patientId: string;
  createdAtUtc: string;
}

export interface DeadLetterResponse {
  id: string;
  type: string;
  attempts: number | string;
  failedAtUtc: string;
  lastError: string;
}

export interface DoctorResponse {
  id: string;
  fullName: string;
}

export interface ForgotPasswordRequest {
  email: string | null;
}

export interface PagedResponseOfBookingArchiveJobResponse {
  items: Array<BookingArchiveJobResponse>;
  page: number | string;
  pageSize: number | string;
  total: number | string;
}

export interface PagedResponseOfBookingListItemResponse {
  items: Array<BookingListItemResponse>;
  page: number | string;
  pageSize: number | string;
  total: number | string;
}

export interface PagedResponseOfDeadLetterResponse {
  items: Array<DeadLetterResponse>;
  page: number | string;
  pageSize: number | string;
  total: number | string;
}

export interface PagedResponseOfPaymentCancellationIntentResponse {
  items: Array<PaymentCancellationIntentResponse>;
  page: number | string;
  pageSize: number | string;
  total: number | string;
}

export interface PagedResponseOfPaymentResponse {
  items: Array<PaymentResponse>;
  page: number | string;
  pageSize: number | string;
  total: number | string;
}

export interface PagedResponseOfPaymentWebhookDeadLetterResponse {
  items: Array<PaymentWebhookDeadLetterResponse>;
  page: number | string;
  pageSize: number | string;
  total: number | string;
}

export interface PagedResponseOfSlotListItemResponse {
  items: Array<SlotListItemResponse>;
  page: number | string;
  pageSize: number | string;
  total: number | string;
}

export interface PagedResponseOfSlotResponse {
  items: Array<SlotResponse>;
  page: number | string;
  pageSize: number | string;
  total: number | string;
}

export interface PagedResponseOfWaitlistResponse {
  items: Array<WaitlistResponse>;
  page: number | string;
  pageSize: number | string;
  total: number | string;
}

export interface PatientResponse {
  id: string;
  name: string;
  email: string;
}

export interface PaymentCancellationIntentResponse {
  id: string;
  paymentId: string;
  bookingId: string;
  patientId: string;
  createdAtUtc: string;
  updatedAtUtc: string;
  completedAtUtc: string | null;
  deadLetteredAtUtc: string | null;
  attempts: number | string;
  lastError: string | null;
}

export interface PaymentCheckoutRequest {
  bookingId: string;
}

export interface PaymentRefundRequest {
  amountCentavos: number | string;
}

export interface PaymentResponse {
  id: string;
  bookingId: string;
  patientId: string;
  status: string;
  amountCentavos: number | string;
  currency: string;
  refundedCentavos: number | string;
  checkoutUrl: string | null;
  providerSessionId: string | null;
  createdAtUtc: string;
  paidAtUtc: string | null;
}

export interface PaymentWebhookDeadLetterResponse {
  id: string;
  provider: string;
  eventId: string;
  eventType: string;
  livemode: boolean;
  attempts: number | string;
  receivedAtUtc: string;
  deadLetteredAtUtc: string | null;
  lastError: string | null;
}

export interface ProblemDetails {
  type?: string | null;
  title?: string | null;
  status?: (number | string) | null;
  detail?: string | null;
  instance?: string | null;
}

export interface RefreshTokenRequest {
  refreshToken: string | null;
}

export interface ResendVerificationRequest {
  email: string | null;
}

export interface ResetPasswordRequest {
  token: string | null;
  newPassword: string | null;
}

export interface ServiceResponse {
  id: string;
  name: string;
  durationMinutes: number | string;
}

export interface SignupRequest {
  name: string | null;
  email: string | null;
  password: string | null;
}

export interface SlotListItemResponse {
  id: string;
  doctorId: string;
  startsAtUtc: string;
  isBooked: boolean;
}

export interface SlotRequest {
  doctorId: string;
  startsAtUtc: string;
}

export interface SlotResponse {
  id: string;
  doctorId: string;
  startsAtUtc: string;
}

export interface TokenRequest {
  email: string | null;
  password: string | null;
}

export interface TokenResponse {
  token: string;
  expiresAtUtc: string;
  role: string;
  refreshToken: string;
  refreshTokenExpiresAtUtc: string;
}

export interface VerifyEmailRequest {
  token: string | null;
}

export interface WaitlistRequest {
  patientId: string;
  doctorId: string;
}

export interface WaitlistResponse {
  id: string;
  patientId: string;
  doctorId: string;
  createdAtUtc: string;
}

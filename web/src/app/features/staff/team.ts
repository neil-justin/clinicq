import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  OnInit,
  ViewChild,
  computed,
  inject,
  signal,
} from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { finalize } from 'rxjs';
import { ClinicApi, toApiError } from '../../core/api/clinic-api';
import { SERVICE_UNAVAILABLE_MESSAGE, isServiceUnavailable } from '../../core/api/service-errors';
import type { StaffInvitationResponse } from '../../core/api/generated/models';
import { ServiceUnavailableAlert } from '../../shared/service-unavailable-alert';

const INVITE_DATE = new Intl.DateTimeFormat('en-US', {
  timeZone: 'Asia/Manila',
  month: 'short',
  day: 'numeric',
  year: 'numeric',
});

export function formatInvitationDate(value: string): string {
  return INVITE_DATE.format(new Date(value));
}

export function invitationExpiry(
  value: string,
  now = Date.now(),
): { expired: boolean; label: string } {
  const diff = new Date(value).getTime() - now;
  if (diff <= 0) {
    const days = Math.floor(Math.abs(diff) / 86_400_000);
    return {
      expired: true,
      label: days >= 1 ? `Expired ${days} day${days === 1 ? '' : 's'} ago` : 'Expired',
    };
  }
  const days = Math.ceil(diff / 86_400_000);
  return { expired: false, label: days <= 1 ? 'Expires today' : `Expires in ${days} days` };
}

@Component({
  selector: 'app-team',
  imports: [ReactiveFormsModule, ServiceUnavailableAlert],
  templateUrl: './team.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Team implements OnInit {
  private readonly fb = inject(FormBuilder);
  private readonly api = inject(ClinicApi);

  @ViewChild('revokeDialog') revokeDialog?: ElementRef<HTMLDialogElement>;

  readonly form = this.fb.nonNullable.group({
    email: ['', [Validators.required, Validators.email, Validators.maxLength(320)]],
    role: ['staff', [Validators.required]],
  });
  readonly submitted = signal(false);
  readonly submitting = signal(false);
  readonly inviteError = signal<string | null>(null);
  readonly successMessage = signal<string | null>(null);

  readonly loading = signal(true);
  readonly listError = signal<string | null>(null);
  readonly unavailable = signal(false);
  readonly invitations = signal<StaffInvitationResponse[]>([]);
  readonly rowBusyId = signal<string | null>(null);
  readonly actionError = signal<string | null>(null);

  readonly revokeTarget = signal<StaffInvitationResponse | null>(null);
  readonly revoking = signal(false);
  readonly revokeError = signal<string | null>(null);

  readonly currentCount = computed(
    () => this.invitations().filter((item) => !invitationExpiry(item.expiresAtUtc).expired).length,
  );
  readonly expiredCount = computed(
    () => this.invitations().filter((item) => invitationExpiry(item.expiresAtUtc).expired).length,
  );

  readonly formatInvitationDate = formatInvitationDate;

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.listError.set(null);
    this.unavailable.set(false);
    this.api
      .listStaffInvitations()
      .pipe(finalize(() => this.loading.set(false)))
      .subscribe({
        next: (invitations) => this.invitations.set(invitations),
        error: (error: unknown) => {
          const apiError = toApiError(error);
          this.unavailable.set(isServiceUnavailable(error));
          this.listError.set(
            this.unavailable()
              ? SERVICE_UNAVAILABLE_MESSAGE
              : apiError.code === 'network_error'
                ? 'Check your connection and try again.'
                : 'Could not load pending invitations. Try again.',
          );
        },
      });
  }

  submit(): void {
    this.submitted.set(true);
    this.form.markAllAsTouched();
    if (this.form.invalid || this.submitting()) return;

    const { email, role } = this.form.getRawValue();
    this.submitting.set(true);
    this.inviteError.set(null);
    this.successMessage.set(null);
    this.api
      .inviteStaff(email.trim(), role)
      .pipe(finalize(() => this.submitting.set(false)))
      .subscribe({
        next: (invitation) => {
          this.invitations.update((items) => [invitation, ...items]);
          this.successMessage.set(
            `Invitation sent to ${invitation.email}. The link expires ${formatInvitationDate(invitation.expiresAtUtc)}.`,
          );
          this.form.reset({ email: '', role: 'staff' });
          this.submitted.set(false);
        },
        error: (error: unknown) => {
          const apiError = toApiError(error);
          if (apiError.code === 'invitation_email_failed') this.load();
          this.inviteError.set(this.inviteMessageFor(apiError.code));
        },
      });
  }

  expiryOf(invitation: StaffInvitationResponse): { expired: boolean; label: string } {
    return invitationExpiry(invitation.expiresAtUtc);
  }

  resend(invitation: StaffInvitationResponse): void {
    if (this.rowBusyId()) return;
    this.rowBusyId.set(invitation.id);
    this.actionError.set(null);
    this.successMessage.set(null);
    this.api
      .resendStaffInvitation(invitation.id)
      .pipe(finalize(() => this.rowBusyId.set(null)))
      .subscribe({
        next: (updated) => {
          this.invitations.update((items) =>
            items.map((item) => (item.id === updated.id ? updated : item)),
          );
          this.successMessage.set(`New link sent to ${updated.email}.`);
        },
        error: (error: unknown) => {
          const apiError = toApiError(error);
          if (apiError.code === 'invitation_closed' || apiError.code === 'invitation_not_found') {
            this.load();
          }
          this.actionError.set(this.actionMessageFor(apiError.code, 'resend'));
        },
      });
  }

  openRevoke(invitation: StaffInvitationResponse): void {
    this.revokeTarget.set(invitation);
    this.revokeError.set(null);
    this.revokeDialog?.nativeElement.showModal();
  }

  closeRevoke(): void {
    if (this.revoking()) return;
    this.revokeDialog?.nativeElement.close();
  }

  onDialogClose(): void {
    this.revokeTarget.set(null);
    this.revokeError.set(null);
  }

  confirmRevoke(): void {
    const target = this.revokeTarget();
    if (!target || this.revoking()) return;
    this.revoking.set(true);
    this.revokeError.set(null);
    this.api
      .revokeStaffInvitation(target.id)
      .pipe(finalize(() => this.revoking.set(false)))
      .subscribe({
        next: () => {
          this.invitations.update((items) => items.filter((item) => item.id !== target.id));
          this.revokeDialog?.nativeElement.close();
          this.successMessage.set(`Invitation for ${target.email} revoked.`);
        },
        error: (error: unknown) => {
          const apiError = toApiError(error);
          if (apiError.code === 'invitation_closed' || apiError.code === 'invitation_not_found') {
            this.revokeDialog?.nativeElement.close();
            this.load();
          }
          this.revokeError.set(this.actionMessageFor(apiError.code, 'revoke'));
        },
      });
  }

  private inviteMessageFor(code: string): string {
    if (code === 'email_taken') return 'An account with that email already exists.';
    if (code === 'invitation_exists') return 'A pending invitation already exists for that email.';
    if (code === 'invalid_email') return 'Enter a valid email address.';
    if (code === 'invalid_role') return 'Choose Staff or Admin.';
    if (code === 'invitation_email_failed')
      return 'The invitation was saved, but the email could not be sent. Use Resend link to try again.';
    if (code === 'network_error') return 'Check your connection and try again.';
    if (code === 'upstream_unavailable' || code === 'service_not_ready')
      return SERVICE_UNAVAILABLE_MESSAGE;
    return 'Could not send the invitation. Try again.';
  }

  private actionMessageFor(code: string, action: 'resend' | 'revoke'): string {
    if (code === 'invitation_closed')
      return action === 'resend'
        ? 'That invitation is no longer pending.'
        : 'That invitation was already accepted.';
    if (code === 'invitation_not_found') return 'That invitation no longer exists.';
    if (code === 'invitation_email_failed')
      return 'The new email could not be sent. Try again.';
    if (code === 'network_error') return 'Check your connection and try again.';
    if (code === 'upstream_unavailable' || code === 'service_not_ready')
      return SERVICE_UNAVAILABLE_MESSAGE;
    return action === 'resend'
      ? 'Could not resend the invitation. Try again.'
      : 'Could not revoke the invitation. Try again.';
  }
}

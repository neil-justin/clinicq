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
import { MatMenuModule } from '@angular/material/menu';
import { Observable, finalize, map } from 'rxjs';
import { ClinicApi, toApiError } from '../../core/api/clinic-api';
import { SERVICE_UNAVAILABLE_MESSAGE, isServiceUnavailable } from '../../core/api/service-errors';
import type {
  StaffAccountResponse,
  StaffInvitationResponse,
} from '../../core/api/generated/models';
import { ServiceUnavailableAlert } from '../../shared/service-unavailable-alert';
import { createSkeletonLoading } from '../../shared/skeleton-loading';

type TeamTab = 'members' | 'invitations';
type MemberAction = 'role' | 'active' | 'sessions';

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
  imports: [ReactiveFormsModule, MatMenuModule, ServiceUnavailableAlert],
  templateUrl: './team.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Team implements OnInit {
  private readonly fb = inject(FormBuilder);
  private readonly api = inject(ClinicApi);

  @ViewChild('revokeDialog') revokeDialog?: ElementRef<HTMLDialogElement>;
  @ViewChild('memberDialog') memberDialog?: ElementRef<HTMLDialogElement>;

  readonly activeTab = signal<TeamTab>('members');
  readonly pageSize = 10;

  readonly form = this.fb.nonNullable.group({
    email: ['', [Validators.required, Validators.email, Validators.maxLength(320)]],
    role: ['staff', [Validators.required]],
  });
  readonly submitted = signal(false);
  readonly submitting = signal(false);
  readonly inviteError = signal<string | null>(null);
  readonly successMessage = signal<string | null>(null);

  readonly members = signal<StaffAccountResponse[]>([]);
  private readonly membersSkeleton = createSkeletonLoading(() => this.members().length === 0);
  readonly membersLoading = this.membersSkeleton.loading;
  readonly membersSkeletonVisible = this.membersSkeleton.visible;
  readonly membersError = signal<string | null>(null);
  readonly membersUnavailable = signal(false);
  readonly membersPage = signal(1);
  readonly membersTotal = signal(0);
  readonly membersTotalPages = computed(() =>
    Math.max(1, Math.ceil(Number(this.membersTotal()) / this.pageSize)),
  );
  readonly memberSuccess = signal<string | null>(null);
  readonly memberTarget = signal<StaffAccountResponse | null>(null);
  readonly memberAction = signal<MemberAction>('role');
  readonly memberWorking = signal(false);
  readonly memberDialogError = signal<string | null>(null);

  readonly listError = signal<string | null>(null);
  readonly unavailable = signal(false);
  readonly invitations = signal<StaffInvitationResponse[]>([]);
  private readonly invitationsSkeleton = createSkeletonLoading(
    () => this.invitations().length === 0,
  );
  readonly loading = this.invitationsSkeleton.loading;
  readonly invitationsSkeletonVisible = this.invitationsSkeleton.visible;
  readonly invitationsPage = signal(1);
  readonly invitationsTotal = signal(0);
  readonly invitationsTotalPages = computed(() =>
    Math.max(1, Math.ceil(Number(this.invitationsTotal()) / this.pageSize)),
  );
  readonly rowBusyId = signal<string | null>(null);
  readonly actionError = signal<string | null>(null);

  readonly revokeTarget = signal<StaffInvitationResponse | null>(null);
  readonly revoking = signal(false);
  readonly revokeError = signal<string | null>(null);

  readonly actionBusy = computed(
    () =>
      this.submitting() ||
      this.memberWorking() ||
      this.rowBusyId() !== null ||
      this.revoking(),
  );

  readonly memberDialogTitle = computed(() => {
    const account = this.memberTarget();
    if (!account) return '';
    switch (this.memberAction()) {
      case 'role':
        return this.memberNextRole(account) === 'admin'
          ? 'Make this account an admin?'
          : 'Make this account staff?';
      case 'active':
        return this.isDeactivated(account) ? 'Reactivate this account?' : 'Deactivate this account?';
      case 'sessions':
        return 'Sign out all sessions?';
    }
  });

  readonly memberDialogCopy = computed(() => {
    const account = this.memberTarget();
    if (!account) return '';
    switch (this.memberAction()) {
      case 'role':
        return this.memberNextRole(account) === 'admin'
          ? `${account.email} will be able to invite, remove and manage staff accounts.`
          : `${account.email} will lose admin access and keep staff access.`;
      case 'active':
        return this.isDeactivated(account)
          ? `${account.email} will be able to sign in again with their existing password.`
          : `${account.email} will be signed out immediately and cannot sign in until reactivated.`;
      case 'sessions':
        return `${account.email} will need to sign in again on every device.`;
    }
  });

  readonly memberDialogConfirm = computed(() => {
    const account = this.memberTarget();
    if (!account) return '';
    switch (this.memberAction()) {
      case 'role':
        return this.memberNextRole(account) === 'admin' ? 'Make admin' : 'Make staff';
      case 'active':
        return this.isDeactivated(account) ? 'Reactivate account' : 'Deactivate account';
      case 'sessions':
        return 'Sign out sessions';
    }
  });

  readonly memberConfirmDanger = computed(
    () => this.memberAction() === 'active' && this.memberTarget() !== null && !this.isDeactivated(this.memberTarget()!),
  );

  readonly formatInvitationDate = formatInvitationDate;

  ngOnInit(): void {
    this.loadMembers();
    this.loadInvitations();
  }

  selectTab(tab: TeamTab): void {
    this.activeTab.set(tab);
  }

  onTabKeydown(event: KeyboardEvent, tab: TeamTab): void {
    if (event.key !== 'ArrowLeft' && event.key !== 'ArrowRight') return;
    event.preventDefault();
    const next: TeamTab = tab === 'members' ? 'invitations' : 'members';
    this.selectTab(next);
    document.getElementById(`team-tab-${next}`)?.focus();
  }

  preventCloseWhileBusy(event: Event, busy: boolean): void {
    if (busy) event.preventDefault();
  }

  isDeactivated(account: StaffAccountResponse): boolean {
    return Boolean(account.deactivatedAtUtc);
  }

  memberNextRole(account: StaffAccountResponse): 'admin' | 'staff' {
    return account.role === 'admin' ? 'staff' : 'admin';
  }

  loadMembers(page = this.membersPage()): void {
    this.membersSkeleton.start();
    this.membersError.set(null);
    this.membersUnavailable.set(false);
    this.api
      .listStaffAccounts({ page, pageSize: this.pageSize })
      .pipe(finalize(() => this.membersSkeleton.stop()))
      .subscribe({
        next: (result) => {
          const total = Number(result.total);
          const pages = Math.max(1, Math.ceil(total / this.pageSize));
          if (page > pages) {
            this.membersPage.set(pages);
            queueMicrotask(() => this.loadMembers(pages));
            return;
          }
          this.membersPage.set(Number(result.page));
          this.membersTotal.set(total);
          this.members.set(result.items);
        },
        error: (error: unknown) => {
          const apiError = toApiError(error);
          this.membersUnavailable.set(isServiceUnavailable(error));
          this.membersError.set(
            this.membersUnavailable()
              ? SERVICE_UNAVAILABLE_MESSAGE
              : apiError.code === 'network_error'
                ? 'Check your connection and try again.'
                : 'Could not load team accounts. Try again.',
          );
        },
      });
  }

  goMembers(page: number): void {
    if (page < 1 || page > this.membersTotalPages() || this.membersLoading()) return;
    this.membersPage.set(page);
    this.loadMembers(page);
  }

  openMemberAction(account: StaffAccountResponse, action: MemberAction): void {
    if (this.actionBusy()) return;
    this.memberTarget.set(account);
    this.memberAction.set(action);
    this.memberDialogError.set(null);
    this.memberDialog?.nativeElement.showModal();
  }

  closeMemberDialog(): void {
    if (this.memberWorking()) return;
    this.memberDialog?.nativeElement.close();
  }

  onMemberDialogClose(): void {
    this.memberTarget.set(null);
    this.memberDialogError.set(null);
  }

  confirmMemberAction(): void {
    const account = this.memberTarget();
    const action = this.memberAction();
    if (!account || this.memberWorking()) return;
    this.memberWorking.set(true);
    this.memberDialogError.set(null);
    this.memberSuccess.set(null);
    const request: Observable<StaffAccountResponse | null> =
      action === 'sessions'
        ? this.api.revokeStaffSessions(account.id).pipe(map(() => null))
        : this.api.updateStaffAccount(
            account.id,
            action === 'role'
              ? { role: this.memberNextRole(account) }
              : { active: this.isDeactivated(account) },
          );
    request.pipe(finalize(() => this.memberWorking.set(false))).subscribe({
      next: (updated) => {
        this.memberDialog?.nativeElement.close();
        this.memberTarget.set(null);
        if (updated) {
          if (action === 'active') {
            this.loadMembers();
          } else {
            this.members.update((items) =>
              items.map((item) => (item.id === updated.id ? updated : item)),
            );
          }
          this.memberSuccess.set(
            action === 'role'
              ? `${updated.email} is now ${updated.role}.`
              : this.isDeactivated(updated)
                ? `${updated.email} deactivated.`
                : `${updated.email} reactivated.`,
          );
        } else {
          this.memberSuccess.set(`Sessions signed out for ${account.email}.`);
        }
      },
      error: (error: unknown) => {
        const apiError = toApiError(error);
        if (apiError.code === 'staff_account_not_found') this.loadMembers();
        this.memberDialogError.set(this.memberMessageFor(apiError.code, action));
      },
    });
  }

  loadInvitations(page = this.invitationsPage()): void {
    this.invitationsSkeleton.start();
    this.listError.set(null);
    this.unavailable.set(false);
    this.api
      .listStaffInvitations({ page, pageSize: this.pageSize })
      .pipe(finalize(() => this.invitationsSkeleton.stop()))
      .subscribe({
        next: (result) => {
          const total = Number(result.total);
          const pages = Math.max(1, Math.ceil(total / this.pageSize));
          if (page > pages) {
            this.invitationsPage.set(pages);
            queueMicrotask(() => this.loadInvitations(pages));
            return;
          }
          this.invitationsPage.set(Number(result.page));
          this.invitationsTotal.set(total);
          this.invitations.set(result.items);
        },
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

  goInvitations(page: number): void {
    if (page < 1 || page > this.invitationsTotalPages() || this.loading()) return;
    this.invitationsPage.set(page);
    this.loadInvitations(page);
  }

  submit(): void {
    this.submitted.set(true);
    this.form.markAllAsTouched();
    if (this.form.invalid || this.submitting() || this.actionBusy()) return;

    const { email, role } = this.form.getRawValue();
    this.submitting.set(true);
    this.inviteError.set(null);
    this.successMessage.set(null);
    this.api
      .inviteStaff(email.trim(), role)
      .pipe(finalize(() => this.submitting.set(false)))
      .subscribe({
        next: (invitation) => {
          this.listError.set(null);
          this.unavailable.set(false);
          if (this.invitationsPage() === 1) {
            this.invitations.update((items) => [invitation, ...items].slice(0, this.pageSize));
            this.invitationsTotal.update((total) => Number(total) + 1);
          } else {
            this.invitationsPage.set(1);
            this.loadInvitations(1);
          }
          this.successMessage.set(
            `Invitation sent to ${invitation.email}. The link expires ${formatInvitationDate(invitation.expiresAtUtc)}.`,
          );
          this.form.reset({ email: '', role: 'staff' });
          this.submitted.set(false);
        },
        error: (error: unknown) => {
          const apiError = toApiError(error);
          if (apiError.code === 'invitation_email_failed') this.loadInvitations();
          this.inviteError.set(this.inviteMessageFor(apiError.code));
        },
      });
  }

  expiryOf(invitation: StaffInvitationResponse): { expired: boolean; label: string } {
    return invitationExpiry(invitation.expiresAtUtc);
  }

  resend(invitation: StaffInvitationResponse): void {
    if (this.actionBusy()) return;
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
            this.loadInvitations();
          }
          this.actionError.set(this.actionMessageFor(apiError.code, 'resend'));
        },
      });
  }

  openRevoke(invitation: StaffInvitationResponse): void {
    if (this.actionBusy()) return;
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
          this.invitationsTotal.update((total) => Math.max(0, Number(total) - 1));
          this.revokeDialog?.nativeElement.close();
          this.successMessage.set(`Invitation for ${target.email} revoked.`);
          this.loadInvitations(this.invitationsPage());
        },
        error: (error: unknown) => {
          const apiError = toApiError(error);
          if (apiError.code === 'invitation_closed' || apiError.code === 'invitation_not_found') {
            this.revokeDialog?.nativeElement.close();
            this.loadInvitations();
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

  private memberMessageFor(code: string, action: MemberAction): string {
    if (code === 'last_admin') return 'At least one active admin account is required.';
    if (code === 'staff_account_not_found') return 'That account no longer exists.';
    if (code === 'network_error') return 'Check your connection and try again.';
    if (code === 'upstream_unavailable' || code === 'service_not_ready')
      return SERVICE_UNAVAILABLE_MESSAGE;
    if (action === 'role') return 'Could not change the role. Try again.';
    if (action === 'sessions') return 'Could not sign out sessions. Try again.';
    return 'Could not update the account. Try again.';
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

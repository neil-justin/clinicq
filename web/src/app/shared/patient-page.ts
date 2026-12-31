import { ChangeDetectionStrategy, Component, inject, input, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { provideNativeDateAdapter } from '@angular/material/core';

type PageVariant = 'find-care' | 'book' | 'confirmation' | 'appointments' | 'waitlist' | 'account' | 'chat' | 'checkout' | 'payment-status';
interface Slot { id: string; time: string; doctor: string; service: string; duration: string }
interface Visit { id: string; when: string; booked: string; ref: string; status: string; payDeposit: boolean; canCancel: boolean }
interface WaitRequest { id: string; doctor: string; requested: string; position: string }
interface ChatMessage { id: string; role: 'assistant' | 'user'; text: string }
interface PatientDemo {
  findCare: { dateLabel: string; doctors: { id: string; name: string }[]; services: { name: string; duration: string }[]; slots: Slot[] };
  book: { doctor: string; service: string; date: string; time: string; patientName: string; patientEmail: string; deposit: string } | null;
  confirmation: { doctor: string; service: string; date: string; time: string; reference: string; deposit: string } | null;
  appointments: Visit[];
  waitlist: { requests: WaitRequest[]; doctors: { id: string; name: string }[] };
  account: { name: string; email: string; initials: string } | null;
  chat: { messages: ChatMessage[]; suggestions: string[] };
  checkout: { reference: string; deposit: string } | null;
  paymentStatus: { amount: string; status: string; reference: string; paidAt: string; doctor: string; visit: string } | null;
}

@Component({
  selector: 'app-patient-page',
  imports: [FormsModule, RouterLink, MatDatepickerModule, MatFormFieldModule, MatInputModule, MatSelectModule],
  providers: [provideNativeDateAdapter()],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="patient-page" [attr.data-variant]="variant()">
      <p class="section-label">{{ label() }}</p>
      <h1 class="display-title">{{ heading() }}</h1>
      <p class="page-intro">{{ intro() }}</p>

      @if (loading()) {
        <div class="surface-card empty-state" role="status"><p>Loading…</p></div>
      } @else if (failed()) {
        <div class="surface-card empty-state" role="alert">
          <h2>Couldn't load this page</h2>
          <p>Check your connection and try again.</p>
          <button class="button-secondary" type="button" (click)="load()">Try again</button>
        </div>
      } @else if (data(); as d) {
        @switch (variant()) {
          @case ('find-care') {
            <form class="surface-card filters" aria-label="Find care filters" (ngSubmit)="search()">
              <div class="filter-field">
                <label class="field-label" for="find-care-date">Date</label>
                <mat-form-field appearance="outline" subscriptSizing="dynamic">
                  <input id="find-care-date" matInput [matDatepicker]="datePicker" [ngModel]="date()" (ngModelChange)="date.set($event)" name="date" aria-label="Date" />
                  <button type="button" matSuffix (click)="datePicker.open()" aria-label="Open calendar">
                    <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true"><rect x="3" y="5" width="18" height="16" rx="3"/><path d="M3 10h18M8 3v4M16 3v4"/></svg>
                  </button>
                  <mat-datepicker #datePicker />
                </mat-form-field>
              </div>
              <div class="filter-field">
                <label class="field-label" for="find-care-doctor">Doctor</label>
                <mat-form-field appearance="outline" subscriptSizing="dynamic">
                  <mat-select id="find-care-doctor" [ngModel]="doctor()" (ngModelChange)="doctor.set($event)" name="doctor" aria-label="Doctor">
                    @for (doctor of d.findCare.doctors; track doctor.id) { <mat-option [value]="doctor.id">{{ doctor.name }}</mat-option> }
                  </mat-select>
                </mat-form-field>
              </div>
              <button class="button-primary search-button" type="submit" [disabled]="!date()">Search</button>
            </form>
            @if (d.findCare.slots.length) {
              <div class="two-column">
                <div>
                  <div class="section-row"><h2>Open slots</h2><span class="section-meta">{{ d.findCare.slots.length }} available</span></div>
                  <hr class="rule" />
                  <ul class="plain-list">
                    @for (slot of d.findCare.slots; track slot.id) {
                      <li class="slot-row">
                        <span class="slot-time">{{ slot.time }}</span>
                        <span class="slot-doctor"><strong>{{ slot.doctor }}</strong><small>{{ slot.service }} · {{ slot.duration }}</small></span>
                        <a class="button-secondary" routerLink="/book">Book slot</a>
                      </li>
                      <li aria-hidden="true"><hr class="rule" /></li>
                    }
                  </ul>
                </div>
                <aside class="side-stack">
                  <div class="surface-card surface-card--tint">
                    <h2>Can't find a time?</h2>
                    <p>Join the waitlist and we'll email you when a slot opens.</p>
                    <a class="text-link" routerLink="/waitlist">Join waitlist →</a>
                  </div>
                  <div class="surface-card">
                    <h2>Doctors</h2>
                    @for (doctor of d.findCare.doctors; track doctor.id) { @if (doctor.id !== 'any') { <p><strong>{{ doctor.name }}</strong><br /><small>General consultation</small></p> } }
                    <hr class="rule" />
                    <h2>Services</h2>
                    @for (service of d.findCare.services; track service.name) { <p>{{ service.name }} <span class="push-right">{{ service.duration }}</span></p> }
                  </div>
                </aside>
              </div>
            } @else {
              <div class="surface-card empty-state">
                <p class="section-label">No open slots</p>
                <h2>No open slots on this date</h2>
                <p>Try another date or join the waitlist. We'll email you when a slot opens.</p>
                <a class="button-primary" routerLink="/waitlist">Join waitlist</a>
              </div>
            }
          }
          @case ('book') {
            @if (d.book; as book) {
              <div class="two-column">
                <div class="surface-card surface-card--tint">
                  <p class="section-label">Selected slot</p>
                  <h2>{{ book.doctor }}</h2>
                  <p>{{ book.date }} · {{ book.time }}</p>
                  <hr class="rule" />
                  <p>Doctor <strong>{{ book.doctor }}</strong></p>
                  <p>Date <strong>{{ book.date }}</strong></p>
                  <p>Time <strong>{{ book.time }}</strong></p>
                </div>
                <div class="surface-card">
                  <p class="section-label">Booking for</p>
                  <p><strong>{{ book.patientName }} · {{ book.patientEmail }}</strong></p>
                  <hr class="rule" />
                  <label class="check-row"><input type="checkbox" [ngModel]="consent()" (ngModelChange)="consent.set($event)" name="consent" /> <span>I agree to pay the booking deposit shown by the clinic and understand that cancelling before the appointment starts refunds any eligible deposit.</span></label>
                  <p class="field-hint">Tick the consent box to confirm your booking.</p>
                  <div class="button-row">
                    <button class="button-primary" type="button" [disabled]="!consent()" (click)="navigate('/book/confirmation')">Confirm booking</button>
                    <a class="button-secondary" routerLink="/">Choose another slot</a>
                  </div>
                </div>
              </div>
            } @else {
              <div class="surface-card empty-state"><h2>No slot selected</h2><p>Choose an open slot from Find care to confirm a booking.</p><a class="button-primary" routerLink="/">Find care</a></div>
            }
          }
          @case ('confirmation') {
            @if (d.confirmation; as c) {
              <div class="surface-card receipt narrow">
                <p class="section-label">Appointment</p>
                <h2>{{ c.doctor }}</h2>
                <p>{{ c.service }}</p>
                <hr class="rule" />
                <p>Date <strong>{{ c.date }}</strong></p>
                <p>Time <strong>{{ c.time }}</strong></p>
                <p>Reference <strong class="reference">{{ c.reference }}</strong></p>
                <hr class="rule" />
                <p class="receipt-total"><span>Deposit due</span><strong>{{ c.deposit }}</strong></p>
                <p class="field-hint">Refunded if you cancel before the visit starts.</p>
              </div>
              <div class="button-row center"><a class="button-primary" routerLink="/checkout">Pay {{ c.deposit }} deposit</a><a class="button-secondary" routerLink="/appointments">View appointments</a><a class="button-secondary" routerLink="/">Book another visit</a></div>
            } @else {
              <div class="surface-card empty-state"><h2>Nothing booked yet</h2><p>When a booking is confirmed, its reference and deposit details appear here.</p><a class="button-primary" routerLink="/">Find care</a></div>
            }
          }
          @case ('appointments') {
            @if (d.appointments.length) {
              <div class="surface-card">
                <h2>Upcoming and past visits</h2>
                <hr class="rule" />
                @for (visit of d.appointments; track visit.id) {
                  <div class="visit-row">
                    <div><strong>{{ visit.when }}</strong><br /><small>Booked {{ visit.booked }} · Ref {{ visit.ref }}</small></div>
                    <span class="status-pill">{{ visit.status }}</span>
                    @if (visit.payDeposit) { <a class="button-primary" routerLink="/checkout">Pay deposit</a> } @else { <span></span> }
                    @if (visit.canCancel) { <button class="button-secondary" type="button" (click)="cancelTarget.set(visit)">Cancel appointment</button> }
                  </div>
                  <hr class="rule" />
                }
                <div class="section-row"><button class="button-secondary" type="button" disabled>Previous</button><small>Page 1 of 1</small><button class="button-secondary" type="button" disabled>Next</button></div>
              </div>
            } @else {
              <div class="surface-card empty-state"><h2>No appointments yet</h2><p>When you book a visit, it will appear here with its reference and deposit status.</p><a class="button-primary" routerLink="/">Find care</a></div>
            }
          }
          @case ('waitlist') {
            <div class="two-column">
              <div class="surface-card">
                <h2>Your requests</h2>
                <p class="field-hint">Status shows open requests. Position follows the order you joined, oldest first.</p>
                <hr class="rule" />
                @if (d.waitlist.requests.length) {
                  @for (request of d.waitlist.requests; track request.id) {
                    <div class="visit-row">
                      <div><strong>{{ request.doctor }}</strong><br /><small>Requested {{ request.requested }}</small></div>
                      <span class="status-pill">On waitlist</span>
                      <span></span>
                      <small>{{ request.position }}</small>
                    </div>
                    <hr class="rule" />
                  }
                } @else {
                  <div class="empty-state"><h2>No waitlist requests</h2><p>Join a doctor's waitlist and we'll email you when an appointment opens.</p></div>
                }
              </div>
              <div class="surface-card">
                <h2>Join a waitlist</h2>
                <div class="filter-field">
                  <label class="field-label" for="waitlist-doctor">Doctor</label>
                  <mat-form-field appearance="outline" subscriptSizing="dynamic">
                    <mat-select id="waitlist-doctor" [ngModel]="waitDoctor()" (ngModelChange)="waitDoctor.set($event)" name="waitDoctor" aria-label="Doctor">
                      @for (doctor of d.waitlist.doctors; track doctor.id) { <mat-option [value]="doctor.name">{{ doctor.name }}</mat-option> }
                    </mat-select>
                  </mat-form-field>
                </div>
                <button class="button-primary" type="button" [disabled]="!waitDoctor()" (click)="joinWaitlist()">Join waitlist</button>
                <p class="field-hint" role="status">{{ waitlistMessage() || "We'll email you when an appointment opens." }}</p>
              </div>
            </div>
          }
          @case ('account') {
            @if (accountDeleted()) {
              <div class="surface-card empty-state"><h2>Account deleted</h2><p>Your profile and data have been removed from this demo.</p></div>
            } @else if (d.account; as account) {
              <div class="surface-card">
                <h2>Profile</h2>
                <hr class="rule" />
                <p>Name <strong>{{ account.name }}</strong></p>
                <p>Email <strong>{{ account.email }}</strong></p>
              </div>
              <div class="two-column even">
                <div class="surface-card">
                  <h2>Download your data</h2>
                  <p>Get a copy of your profile, appointments, waitlist requests and payment records.</p>
                  <button class="button-secondary" type="button" (click)="downloadData()">Download my data</button>
                </div>
                <div class="surface-card">
                  <h2>Delete your account</h2>
                  <p>Permanently erase your profile, appointments and waitlist requests. Records kept for audit and financial requirements stay under an anonymous identifier.</p>
                  <button class="button-danger" type="button" (click)="deleteDialog.set(true)">Delete my account</button>
                </div>
              </div>
              @if (downloadMessage()) { <p class="field-hint" role="status">{{ downloadMessage() }}</p> }
            } @else {
              <div class="surface-card empty-state"><h2>No account details yet</h2><p>Your profile, data download and account deletion controls will appear here.</p><button class="button-secondary" type="button" disabled>Download my data</button></div>
            }
          }
          @case ('chat') {
            <div class="surface-card chat-thread">
              @if (messages().length) {
                @for (message of messages(); track message.id) {
                  <p class="section-label">{{ message.role === 'user' ? 'You' : 'Clinicq assistant' }}</p>
                  <p class="bubble" [class.bubble--user]="message.role === 'user'">{{ message.text }}</p>
                }
              } @else {
                <div class="empty-state"><h2>What can we help with?</h2><p>Ask about clinic services, opening hours or open appointment dates.</p></div>
              }
              @if (d.chat.suggestions.length) {
                <div class="button-row">
                  @for (suggestion of d.chat.suggestions; track suggestion) { <button class="button-secondary" type="button" (click)="message.set(suggestion)">{{ suggestion }}</button> }
                </div>
              }
              <hr class="rule" />
              <label class="field-label" for="chat-message">Your message</label>
              <textarea id="chat-message" rows="2" placeholder="Ask about services, hours or open slots" [ngModel]="message()" (ngModelChange)="message.set($event)" name="message"></textarea>
              <p class="field-hint">Up to 2,000 characters.</p>
              <div class="button-row">
                <button class="button-primary" type="button" [disabled]="!message().trim()" (click)="sendMessage()">Send message</button>
                <button class="button-secondary" type="button" [disabled]="!message()" (click)="message.set('')">Clear</button>
              </div>
            </div>
          }
          @case ('checkout') {
            @if (d.checkout; as checkout) {
              <div class="two-column">
                <div class="surface-card surface-card--tint">
                  <p class="section-label">Booking</p>
                  <p>Reference <strong class="reference">{{ checkout.reference }}</strong></p>
                  <p>Deposit due <strong>{{ checkout.deposit }}</strong></p>
                  <hr class="rule" />
                  <p class="field-hint">Keep this reference handy if you contact the clinic.</p>
                </div>
                <div class="surface-card">
                  <p class="section-label">Secure checkout</p>
                  <h2>Continue to PayMongo</h2>
                  <p>You'll finish paying on PayMongo's hosted checkout page. You will return here automatically after paying.</p>
                  <hr class="rule" />
                  <ol class="steps"><li>Continue to checkout — opens the secure hosted page.</li><li>Pay the deposit — amount shown before you confirm.</li><li>Return to Clinicq — payment status updates automatically.</li></ol>
                  <div class="button-row"><a class="button-primary" routerLink="/checkout/return">Continue to checkout · ₱500</a><a class="button-secondary" routerLink="/appointments">Back to appointments</a></div>
                </div>
              </div>
            } @else {
              <div class="surface-card empty-state"><h2>No deposit due</h2><p>There is no booking waiting for a deposit right now.</p><a class="button-primary" routerLink="/appointments">View appointments</a></div>
            }
          }
          @case ('payment-status') {
            @if (d.paymentStatus; as payment) {
              <div class="two-column even">
                <div class="surface-card surface-card--tint">
                  <p class="section-label">Deposit</p>
                  <h2 class="amount">{{ payment.amount }}</h2>
                  <hr class="rule" />
                  <p>Status <span class="status-pill">{{ payment.status }}</span></p>
                  <p>Booking reference <strong class="reference">{{ payment.reference }}</strong></p>
                  <p>Paid <strong>{{ payment.paidAt }}</strong></p>
                </div>
                <div class="surface-card">
                  <p class="section-label">Status</p>
                  <h2>Your deposit is paid</h2>
                  <p>Your appointment is confirmed.</p>
                  <hr class="rule" />
                  <p class="field-hint">If you cancel before the appointment starts, any eligible deposit is refunded automatically. Refunds can take a few days to appear.</p>
                  <div class="button-row"><a class="button-primary" routerLink="/appointments">View appointments</a><a class="button-secondary" routerLink="/">Back to Find care</a></div>
                </div>
              </div>
            } @else {
              <div class="surface-card empty-state"><h2>No payment to track</h2><p>When you start a deposit payment, its status will appear here.</p><a class="button-primary" routerLink="/appointments">View appointments</a></div>
            }
          }
        }
      }

      @if (cancelTarget(); as target) {
        <div class="modal-backdrop" role="presentation" (click)="cancelTarget.set(null)">
          <div class="modal-card" role="dialog" aria-modal="true" aria-labelledby="cancel-title" (click)="$event.stopPropagation()">
            <h2 id="cancel-title">Cancel this appointment?</h2>
            <p>{{ target.when }} will be removed from your schedule.</p>
            <p>If you cancel before the appointment starts, any eligible deposit is refunded automatically.</p>
            <div class="button-row end"><button class="button-secondary" type="button" (click)="cancelTarget.set(null)">Keep appointment</button><button class="button-danger" type="button" (click)="confirmCancel(target.id)">Cancel appointment</button></div>
          </div>
        </div>
      }
      @if (deleteDialog()) {
        <div class="modal-backdrop" role="presentation" (click)="deleteDialog.set(false)">
          <div class="modal-card" role="dialog" aria-modal="true" aria-labelledby="delete-title" (click)="$event.stopPropagation()">
            <h2 id="delete-title">Delete your account?</h2>
            <p>This permanently erases your profile, appointments and waitlist requests.</p>
            <label class="check-row"><input type="checkbox" [ngModel]="deleteConsent()" (ngModelChange)="deleteConsent.set($event)" name="deleteConsent" /> <span>I understand this cannot be undone.</span></label>
            <p class="field-hint">Delete my account stays disabled until this is checked.</p>
            <div class="button-row end"><button class="button-secondary" type="button" (click)="deleteDialog.set(false)">Keep my account</button><button class="button-danger" type="button" [disabled]="!deleteConsent()" (click)="confirmDelete()">Delete my account</button></div>
          </div>
        </div>
      }
    </section>
  `,
})
export class PatientPage {
  readonly variant = input.required<PageVariant>();
  private readonly http = inject(HttpClient);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);

  readonly loading = signal(true);
  readonly failed = signal(false);
  readonly data = signal<PatientDemo | null>(null);
  readonly date = signal<Date | null>(null);
  readonly doctor = signal('any');
  readonly consent = signal(false);
  readonly cancelTarget = signal<Visit | null>(null);
  readonly waitDoctor = signal('');
  readonly waitlistMessage = signal('');
  readonly downloadMessage = signal('');
  readonly deleteDialog = signal(false);
  readonly deleteConsent = signal(false);
  readonly accountDeleted = signal(false);
  readonly messages = signal<ChatMessage[]>([]);
  readonly message = signal('');

  constructor() {
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.failed.set(false);
    const state = this.route.snapshot.queryParamMap.get('state') === 'empty' ? 'empty' : 'data';
    this.http.get<PatientDemo>(`/bff/patient-demo?state=${state}`).subscribe({
      next: (data) => {
        this.data.set(data);
        this.messages.set([...data.chat.messages]);
        if (this.variant() === 'find-care' && !this.date()) {
          const parsed = new Date(data.findCare.dateLabel);
          if (!Number.isNaN(parsed.getTime())) this.date.set(parsed);
        }
        this.loading.set(false);
      },
      error: () => {
        this.failed.set(true);
        this.loading.set(false);
      },
    });
  }

  search(): void { this.failed.set(false); }
  navigate(url: string): void { this.router.navigateByUrl(url); }

  confirmCancel(id: string): void {
    this.data.update((d) => d ? { ...d, appointments: d.appointments.filter((a) => a.id !== id) } : d);
    this.cancelTarget.set(null);
  }

  joinWaitlist(): void {
    if (!this.waitDoctor()) return;
    const request: WaitRequest = { id: `w${Date.now()}`, doctor: this.waitDoctor(), requested: 'Today', position: 'Position #1' };
    this.data.update((d) => d ? { ...d, waitlist: { ...d.waitlist, requests: [request, ...d.waitlist.requests] } } : d);
    this.waitlistMessage.set(`You're on the waitlist for ${request.doctor}.`);
    this.waitDoctor.set('');
  }

  downloadData(): void {
    const account = this.data()?.account;
    if (!account) return;
    this.downloadMessage.set(`Prepared a copy of the data for ${account.email}.`);
  }

  confirmDelete(): void {
    this.deleteDialog.set(false);
    this.accountDeleted.set(true);
  }

  sendMessage(): void {
    const text = this.message().trim();
    if (!text) return;
    this.messages.update((messages) => [...messages, { id: `u${Date.now()}`, role: 'user', text }]);
    this.message.set('');
  }

  private readonly copy: Record<PageVariant, { label: string; heading: string; intro: string }> = {
    'find-care': { label: 'Find care', heading: 'Find care and book a visit', intro: 'Choose a doctor, pick an open slot and confirm your booking.' },
    book: { label: 'Booking', heading: 'Confirm your booking', intro: 'Review the slot and confirm. Pay any deposit after you book.' },
    confirmation: { label: 'Booking', heading: 'Booking confirmed', intro: 'Your appointment has been booked.' },
    appointments: { label: 'Appointments', heading: 'Your appointments', intro: 'Review upcoming visits and cancel any appointment you no longer need.' },
    waitlist: { label: 'Waitlist', heading: 'Waitlist requests', intro: "Join a doctor's waitlist and we will email you when an appointment opens." },
    account: { label: 'Account', heading: 'Account and data', intro: 'Review your details and control your data.' },
    chat: { label: 'Assistant', heading: 'Ask Clinicq', intro: 'Ask about clinic services, opening hours or open appointment dates.' },
    checkout: { label: 'Deposit', heading: 'Pay your deposit', intro: "Deposits are paid on PayMongo's secure hosted checkout page." },
    'payment-status': { label: 'Deposit', heading: 'Payment status', intro: 'Track your booking deposit after returning from PayMongo.' },
  };

  label(): string { return this.copy[this.variant()].label; }
  heading(): string { return this.copy[this.variant()].heading; }
  intro(): string { return this.copy[this.variant()].intro; }
}

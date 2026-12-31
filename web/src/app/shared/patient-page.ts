import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';

type PageVariant =
  | 'find-care'
  | 'book'
  | 'confirmation'
  | 'appointments'
  | 'waitlist'
  | 'account'
  | 'chat'
  | 'checkout'
  | 'payment-status';

@Component({
  selector: 'app-patient-page',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="patient-page" [attr.data-variant]="variant()">
      @if (variant() === 'find-care') {
        <p class="section-label">Find care</p>
        <h1 class="display-title">Find care and book a visit</h1>
        <p class="page-intro">Choose a doctor, pick an open slot and confirm your booking.</p>
        <form class="surface-card filters" aria-label="Find care filters">
          <label class="field">
            <span>Date</span>
            <input type="text" value="Wed, Jan 6, 2027" aria-label="Date" />
          </label>
          <label class="field">
            <span>Doctor</span>
            <select aria-label="Doctor"><option>Any doctor</option><option>Dr. Maria Santos</option><option>Dr. Jose Reyes</option></select>
          </label>
          <a class="button-primary" routerLink="/book">Search</a>
        </form>
        <div class="two-column">
          <div>
            <div class="section-row"><h2>Open slots</h2><span class="section-meta">3 available</span></div>
            <hr class="rule" />
            <ul class="plain-list">
              @for (slot of slots; track slot.time) {
                <li class="slot-row">
                  <span class="slot-time">{{ slot.time }}</span>
                  <span class="slot-doctor"><strong>{{ slot.doctor }}</strong><small>General consultation · 30 min</small></span>
                  <a class="button-secondary" routerLink="/book">Book slot</a>
                </li>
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
              <p><strong>Dr. Maria Santos</strong><br /><small>General consultation</small></p>
              <p><strong>Dr. Jose Reyes</strong><br /><small>General consultation</small></p>
              <hr class="rule" />
              <h2>Services</h2>
              <p>General consultation <span class="push-right">30 min</span></p>
              <p>Follow-up visit <span class="push-right">20 min</span></p>
            </div>
          </aside>
        </div>
      } @else {
        <a class="back-link" [routerLink]="backLink()">← {{ backLabel() }}</a>
        <p class="section-label">{{ label() }}</p>
        <h1 class="display-title">{{ heading() }}</h1>
        <p class="page-intro">{{ intro() }}</p>

        @switch (variant()) {
          @case ('book') {
            <div class="two-column">
              <div class="surface-card surface-card--tint">
                <p class="section-label">Selected slot</p>
                <h2>Dr. Maria Santos</h2>
                <p>Wed, Jan 6, 2027 · 9:00 AM</p>
                <hr class="rule" />
                <p>Doctor <strong>Dr. Maria Santos</strong></p>
                <p>Date <strong>Wed, Jan 6, 2027</strong></p>
                <p>Time <strong>9:00 – 9:30 AM</strong></p>
              </div>
              <div class="surface-card">
                <p class="section-label">Booking for</p>
                <p><strong>Ana Cruz · ana@example.com</strong></p>
                <hr class="rule" />
                <label class="check-row"><input type="checkbox" /> <span>I agree to pay the booking deposit shown by the clinic and understand that cancelling before the appointment starts refunds any eligible deposit.</span></label>
                <p class="field-hint">Tick the consent box to confirm your booking.</p>
                <div class="button-row">
                  <button class="button-primary" type="button" disabled>Confirm booking</button>
                  <a class="button-secondary" routerLink="/">Choose another slot</a>
                </div>
              </div>
            </div>
          }
          @case ('confirmation') {
            <div class="surface-card receipt narrow">
              <p class="section-label">Appointment</p>
              <h2>Dr. Maria Santos</h2>
              <p>General consultation · 30 min</p>
              <hr class="rule" />
              <p>Date <strong>Wed, Jan 6, 2027</strong></p>
              <p>Time <strong>9:00 – 9:30 AM</strong></p>
              <p>Reference <strong class="reference">BK-10482</strong></p>
              <hr class="rule" />
              <p class="receipt-total"><span>Deposit due</span><strong>₱500.00</strong></p>
              <p class="field-hint">Refunded if you cancel before the visit starts.</p>
            </div>
            <div class="button-row center">
              <a class="button-primary" routerLink="/checkout">Pay ₱500 deposit</a>
              <a class="button-secondary" routerLink="/appointments">View appointments</a>
              <a class="button-secondary" routerLink="/">Book another visit</a>
            </div>
          }
          @case ('appointments') {
            <div class="surface-card">
              <h2>Upcoming and past visits</h2>
              <hr class="rule" />
              @for (visit of visits; track visit.ref) {
                <div class="visit-row">
                  <div><strong>{{ visit.when }}</strong><br /><small>Booked {{ visit.booked }} · Ref {{ visit.ref }}</small></div>
                  <span class="status-pill">{{ visit.status }}</span>
                  @if (visit.pay) { <a class="button-primary" routerLink="/checkout">Pay deposit</a> }
                  @if (visit.cancel) { <button class="button-secondary" type="button">Cancel appointment</button> }
                </div>
                <hr class="rule" />
              }
              <div class="section-row"><button class="button-secondary" type="button">Previous</button><small>Page 1 of 2 · 5 total</small><button class="button-secondary" type="button">Next</button></div>
            </div>
          }
          @case ('waitlist') {
            <div class="two-column">
              <div class="surface-card">
                <h2>Your requests</h2>
                <p class="field-hint">Status shows open requests. Position follows the order you joined, oldest first.</p>
                <hr class="rule" />
                @for (request of waitlist; track request.position) {
                  <div class="visit-row">
                    <div><strong>{{ request.doctor }}</strong><br /><small>Requested {{ request.requested }}</small></div>
                    <span class="status-pill">On waitlist</span>
                    <small>{{ request.position }}</small>
                  </div>
                  <hr class="rule" />
                }
              </div>
              <div class="surface-card">
                <h2>Join a waitlist</h2>
                <label class="field"><span>Doctor</span><select aria-label="Waitlist doctor"><option>Dr. Jose Reyes</option><option>Dr. Maria Santos</option></select></label>
                <button class="button-primary" type="button">Join waitlist</button>
                <p class="field-hint">We'll email you when an appointment opens.</p>
              </div>
            </div>
          }
          @case ('account') {
            <div class="surface-card">
              <h2>Profile</h2>
              <hr class="rule" />
              <p>Name <strong>Ana Cruz</strong></p>
              <p>Email <strong>ana@example.com</strong></p>
            </div>
            <div class="two-column even">
              <div class="surface-card">
                <h2>Download your data</h2>
                <p>Get a copy of your profile, appointments, waitlist requests and payment records.</p>
                <button class="button-secondary" type="button">Download my data</button>
              </div>
              <div class="surface-card">
                <h2>Delete your account</h2>
                <p>Permanently erase your profile, appointments and waitlist requests. Records kept for audit and financial requirements stay under an anonymous identifier.</p>
                <button class="button-danger" type="button">Delete my account</button>
              </div>
            </div>
          }
          @case ('chat') {
            <div class="surface-card chat-thread">
              <p class="section-label">Clinicq assistant</p>
              <p class="bubble">We offer general consultations and follow-up visits. General consultations last 30 minutes and follow-ups last 20 minutes.</p>
              <p class="bubble bubble--user">What times are open on January 6 for a general consultation?</p>
              <p class="section-label">Clinicq assistant</p>
              <p class="bubble">On Wed, Jan 6, 2027, open slots are 9:00 AM and 2:15 PM with Dr. Maria Santos, and 10:30 AM with Dr. Jose Reyes.</p>
              <hr class="rule" />
              <label class="field"><span>Your message</span><textarea rows="2" placeholder="Ask about services, hours or open slots"></textarea></label>
              <p class="field-hint">Up to 2,000 characters.</p>
              <button class="button-primary" type="button" disabled>Send message</button>
            </div>
          }
          @case ('checkout') {
            <div class="two-column">
              <div class="surface-card surface-card--tint">
                <p class="section-label">Booking</p>
                <p>Reference <strong>BK-10482</strong></p>
                <p>Deposit due <strong>₱500.00</strong></p>
                <hr class="rule" />
                <p class="field-hint">Keep this reference handy if you contact the clinic.</p>
              </div>
              <div class="surface-card">
                <p class="section-label">Secure checkout</p>
                <h2>Continue to PayMongo</h2>
                <p>You'll finish paying on PayMongo's hosted checkout page. You will return here automatically after paying.</p>
                <hr class="rule" />
                <ol class="steps"><li>Continue to checkout — opens the secure hosted page.</li><li>Pay the deposit — amount shown before you confirm.</li><li>Return to Clinicq — payment status updates automatically.</li></ol>
                <div class="button-row"><a class="button-primary" routerLink="/checkout">Continue to checkout · ₱500</a><a class="button-secondary" routerLink="/appointments">Back to appointments</a></div>
              </div>
            </div>
          }
          @case ('payment-status') {
            <div class="two-column even">
              <div class="surface-card surface-card--tint">
                <p class="section-label">Deposit</p>
                <h2 class="amount">₱500.00</h2>
                <hr class="rule" />
                <p>Status <span class="status-pill">Paid</span></p>
                <p>Booking reference <strong class="reference">BK-10482</strong></p>
                <p>Paid <strong>Jan 6, 2027 · 9:04 AM</strong></p>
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
          }
        }
      }
    </section>
  `,
})
export class PatientPage {
  readonly variant = input.required<PageVariant>();

  readonly slots = [
    { time: '9:00 AM', doctor: 'Dr. Maria Santos' },
    { time: '10:30 AM', doctor: 'Dr. Jose Reyes' },
    { time: '2:15 PM', doctor: 'Dr. Maria Santos' },
  ];
  readonly visits = [
    { when: 'Wed, Jan 6, 2027 · 9:00 AM', booked: 'Dec 30, 2026', ref: 'BK-10482', status: 'Upcoming', pay: true, cancel: true },
    { when: 'Thu, Jan 14, 2027 · 2:15 PM', booked: 'Jan 2, 2027', ref: 'BK-10503', status: 'Deposit paid', pay: false, cancel: true },
    { when: 'Wed, Dec 16, 2026 · 10:30 AM', booked: 'Dec 10, 2026', ref: 'BK-10311', status: 'Past', pay: false, cancel: false },
  ];
  readonly waitlist = [
    { doctor: 'Dr. Maria Santos', requested: 'Jan 2, 2027', position: 'Position #1' },
    { doctor: 'Dr. Jose Reyes', requested: 'Jan 3, 2027', position: 'Position #2' },
  ];

  private readonly copy: Record<PageVariant, { label: string; heading: string; intro: string; back: string; backLabel: string }> = {
    'find-care': { label: 'Find care', heading: 'Find care and book a visit', intro: 'Choose a doctor, pick an open slot and confirm your booking.', back: '', backLabel: '' },
    book: { label: 'Booking', heading: 'Confirm your booking', intro: 'Review the slot and confirm. Pay any deposit after you book.', back: '/', backLabel: 'Back to Find care' },
    confirmation: { label: 'Booking', heading: 'Booking confirmed', intro: "You're booked with Dr. Maria Santos.", back: '/', backLabel: 'Back to Find care' },
    appointments: { label: 'Appointments', heading: 'Your appointments', intro: 'Review upcoming visits and cancel any appointment you no longer need.', back: '/', backLabel: 'Back to Find care' },
    waitlist: { label: 'Waitlist', heading: 'Waitlist requests', intro: "Join a doctor's waitlist and we will email you when an appointment opens.", back: '/', backLabel: 'Back to Find care' },
    account: { label: 'Account', heading: 'Account and data', intro: 'Review your details and control your data.', back: '/', backLabel: 'Back to Find care' },
    chat: { label: 'Assistant', heading: 'Ask Clinicq', intro: 'Ask about clinic services, opening hours or open appointment dates.', back: '/', backLabel: 'Back to Find care' },
    checkout: { label: 'Deposit', heading: 'Pay your deposit', intro: "Deposits are paid on PayMongo's secure hosted checkout page.", back: '/appointments', backLabel: 'Back to appointments' },
    'payment-status': { label: 'Deposit', heading: 'Payment status', intro: 'Track your booking deposit after returning from PayMongo.', back: '/appointments', backLabel: 'Back to appointments' },
  };

  label(): string { return this.copy[this.variant()].label; }
  heading(): string { return this.copy[this.variant()].heading; }
  intro(): string { return this.copy[this.variant()].intro; }
  backLink(): string { return this.copy[this.variant()].back; }
  backLabel(): string { return this.copy[this.variant()].backLabel; }
}

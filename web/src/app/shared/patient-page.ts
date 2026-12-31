import { ChangeDetectionStrategy, Component, computed, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { MatDatepickerModule } from '@angular/material/datepicker';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { provideNativeDateAdapter } from '@angular/material/core';

type PageVariant = 'find-care' | 'book' | 'confirmation' | 'appointments' | 'waitlist' | 'account' | 'chat' | 'checkout' | 'payment-status';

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

      @switch (variant()) {
        @case ('find-care') {
          <form class="surface-card filters" aria-label="Find care filters" (ngSubmit)="submitted.set(true)">
            <div class="filter-field">
              <label class="field-label" for="find-care-date">Date</label>
              <mat-form-field appearance="outline" subscriptSizing="dynamic">
                <input id="find-care-date" matInput [matDatepicker]="datePicker" [ngModel]="date()" (ngModelChange)="date.set($event); touched.set(true)" name="date" aria-label="Date" />
                <button type="button" matSuffix (click)="datePicker.open()" aria-label="Open calendar">
                  <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="1.8" aria-hidden="true"><rect x="3" y="5" width="18" height="16" rx="3"/><path d="M3 10h18M8 3v4M16 3v4"/></svg>
                </button>
                <mat-datepicker #datePicker />
              </mat-form-field>
            </div>
            <div class="filter-field">
              <label class="field-label" for="find-care-doctor">Doctor</label>
              <mat-form-field appearance="outline" subscriptSizing="dynamic">
                <mat-select id="find-care-doctor" [ngModel]="doctor()" (ngModelChange)="doctor.set($event); touched.set(true)" name="doctor" aria-label="Doctor">
                  <mat-option value="any">Any doctor</mat-option>
                </mat-select>
              </mat-form-field>
            </div>
            <button class="button-primary search-button" type="submit" [disabled]="!date()">Search</button>
          </form>
          <div class="surface-card empty-state">
            <p class="section-label">No open slots</p>
            <h2>No open slots yet</h2>
            <p>Pick a date and doctor, then search to see available times.</p>
            @if (touched() && date() && submitted()) {
              <p class="field-hint" role="status">No slots are loaded yet. Try another date later.</p>
            }
          </div>
        }
        @case ('book') {
          <div class="surface-card empty-state">
            <p class="section-label">Booking</p>
            <h2>No slot selected</h2>
            <p>Choose an open slot from Find care to confirm a booking.</p>
            <a class="button-primary" routerLink="/">Find care</a>
          </div>
        }
        @case ('confirmation') {
          <div class="surface-card empty-state">
            <p class="section-label">Booking</p>
            <h2>Nothing booked yet</h2>
            <p>When a booking is confirmed, its reference and deposit details appear here.</p>
            <a class="button-primary" routerLink="/">Find care</a>
          </div>
        }
        @case ('appointments') {
          <div class="surface-card empty-state">
            <p class="section-label">Appointments</p>
            <h2>No appointments yet</h2>
            <p>When you book a visit, it will appear here with its reference and deposit status.</p>
            <a class="button-primary" routerLink="/">Find care</a>
          </div>
        }
        @case ('waitlist') {
          <div class="surface-card empty-state">
            <p class="section-label">Waitlist</p>
            <h2>No waitlist requests</h2>
            <p>Join a doctor's waitlist and we'll email you when an appointment opens.</p>
            <a class="button-primary" routerLink="/">Find care</a>
          </div>
        }
        @case ('account') {
          <div class="surface-card empty-state">
            <p class="section-label">Account</p>
            <h2>No account details yet</h2>
            <p>Your profile, data download and account deletion controls will appear here when account data is connected.</p>
            <div class="button-row">
              <button class="button-secondary" type="button" disabled>Download my data</button>
              <button class="button-danger" type="button" disabled>Delete my account</button>
            </div>
          </div>
        }
        @case ('chat') {
          <div class="surface-card chat-thread">
            <div class="empty-state">
              <p class="section-label">Assistant</p>
              <h2>What can we help with?</h2>
              <p>Ask about clinic services, opening hours or open appointment dates.</p>
            </div>
            <label class="field" for="chat-message"><span>Your message</span></label>
            <textarea id="chat-message" rows="2" placeholder="Ask about services, hours or open slots" [ngModel]="message()" (ngModelChange)="message.set($event)" name="message"></textarea>
            <p class="field-hint">Up to 2,000 characters.</p>
            <div class="button-row">
              <button class="button-primary" type="button" [disabled]="!message().trim()">Send message</button>
              <button class="button-secondary" type="button" [disabled]="!message()" (click)="message.set('')">Clear</button>
            </div>
          </div>
        }
        @case ('checkout') {
          <div class="surface-card empty-state">
            <p class="section-label">Deposit</p>
            <h2>No deposit due</h2>
            <p>There is no booking waiting for a deposit right now.</p>
            <a class="button-primary" routerLink="/appointments">View appointments</a>
          </div>
        }
        @case ('payment-status') {
          <div class="surface-card empty-state">
            <p class="section-label">Deposit</p>
            <h2>No payment to track</h2>
            <p>When you start a deposit payment, its status will appear here.</p>
            <a class="button-primary" routerLink="/appointments">View appointments</a>
          </div>
        }
      }
    </section>
  `,
})
export class PatientPage {
  readonly variant = input.required<PageVariant>();
  readonly date = signal<Date | null>(null);
  readonly doctor = signal<string>('any');
  readonly touched = signal(false);
  readonly submitted = signal(false);
  readonly message = signal('');
  readonly canSearch = computed(() => this.date() !== null);

  private readonly copy: Record<PageVariant, { label: string; heading: string; intro: string }> = {
    'find-care': { label: 'Find care', heading: 'Find care and book a visit', intro: 'Choose a doctor, pick an open slot and confirm your booking.' },
    book: { label: 'Booking', heading: 'Confirm your booking', intro: 'Review the slot and confirm. Pay any deposit after you book.' },
    confirmation: { label: 'Booking', heading: 'Booking confirmed', intro: 'Your confirmation and reference will appear here after booking.' },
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

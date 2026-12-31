import { CanActivateFn, Router, Routes } from '@angular/router';
import { inject } from '@angular/core';
import { patientGuard } from '../../core/auth/auth.guards';

const requireSlot: CanActivateFn = (route) => {
  const query = route.queryParamMap;
  return query.get('slotId') && query.get('start') ? true : inject(Router).createUrlTree(['/']);
};

const requireBooking: CanActivateFn = (route) =>
  route.queryParamMap.get('bookingId')
    ? true
    : inject(Router).createUrlTree(['/appointments']);

export const BOOKINGS_ROUTES: Routes = [
  {
    path: 'book/confirmation',
    title: 'Booking confirmed — Clinicq',
    canActivate: [patientGuard, requireBooking],
    loadComponent: () => import('./confirmation').then((m) => m.BookingConfirmation),
  },
  {
    path: 'book',
    title: 'Confirm booking — Clinicq',
    canActivate: [patientGuard, requireSlot],
    loadComponent: () => import('./book').then((m) => m.Book),
  },
  {
    path: 'appointments',
    title: 'Appointments — Clinicq',
    canActivate: [patientGuard],
    loadComponent: () => import('./appointments').then((m) => m.Appointments),
  },
];

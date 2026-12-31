import { CanActivateFn, Router, Routes } from '@angular/router';
import { inject } from '@angular/core';
import { patientGuard } from '../../core/auth/auth.guards';

const requireBooking: CanActivateFn = (route) =>
  route.queryParamMap.get('bookingId')
    ? true
    : inject(Router).createUrlTree(['/appointments']);

const requirePaymentContext: CanActivateFn = (route) => {
  const query = route.queryParamMap;
  const pending =
    typeof sessionStorage !== 'undefined' && sessionStorage.getItem('clinicq.pendingPaymentId');
  return query.get('paymentId') || query.get('bookingId') || pending
    ? true
    : inject(Router).createUrlTree(['/appointments']);
};

export const PAYMENTS_ROUTES: Routes = [
  {
    path: 'checkout',
    title: 'Pay deposit — Clinicq',
    canActivate: [patientGuard, requireBooking],
    loadComponent: () => import('./checkout').then((m) => m.Checkout),
  },
  {
    path: 'checkout/return',
    title: 'Payment status — Clinicq',
    canActivate: [patientGuard, requirePaymentContext],
    loadComponent: () => import('./payment-status').then((m) => m.PaymentStatus),
  },
  {
    path: 'payments/return',
    title: 'Payment status — Clinicq',
    canActivate: [patientGuard, requirePaymentContext],
    loadComponent: () => import('./payment-status').then((m) => m.PaymentStatus),
  },
  {
    path: 'payments/cancel',
    redirectTo: '/appointments',
  },
];

// Design fixtures for the patient routes until real data is wired end to end.
export function patientDemo(state = 'data') {
  const empty = state === 'empty';
  return {
    findCare: {
      dateLabel: 'Wed, Jan 6, 2027',
      doctors: [
        { id: 'any', name: 'Any doctor' },
        { id: 'maria', name: 'Dr. Maria Santos' },
        { id: 'jose', name: 'Dr. Jose Reyes' },
      ],
      services: [
        { name: 'General consultation', duration: '30 min' },
        { name: 'Follow-up visit', duration: '20 min' },
      ],
      slots: empty
        ? []
        : [
            { id: '0900', time: '9:00 AM', doctor: 'Dr. Maria Santos', service: 'General consultation', duration: '30 min' },
            { id: '1030', time: '10:30 AM', doctor: 'Dr. Jose Reyes', service: 'General consultation', duration: '30 min' },
            { id: '1415', time: '2:15 PM', doctor: 'Dr. Maria Santos', service: 'General consultation', duration: '30 min' },
          ],
    },
    book: empty
      ? null
      : {
          doctor: 'Dr. Maria Santos',
          service: 'General consultation',
          date: 'Wed, Jan 6, 2027',
          time: '9:00 – 9:30 AM',
          patientName: 'Neil Justin Mallari',
          patientEmail: 'neiljustinmallari.work@gmail.com',
          deposit: '₱500.00',
        },
    confirmation: empty
      ? null
      : {
          doctor: 'Dr. Maria Santos',
          service: 'General consultation · 30 min',
          date: 'Wednesday, January 6, 2027',
          time: '9:00 – 9:30 AM',
          reference: 'BK-10482',
          deposit: '₱500.00',
        },
    appointments: empty
      ? []
      : [
          { id: 'a1', when: 'Wed, Jan 6, 2027 · 9:00 AM', booked: 'Dec 30, 2026', ref: 'BK-10482', status: 'Upcoming', payDeposit: true, canCancel: true },
          { id: 'a2', when: 'Thu, Jan 14, 2027 · 2:15 PM', booked: 'Jan 2, 2027', ref: 'BK-10503', status: 'Deposit paid', payDeposit: false, canCancel: true },
          { id: 'a3', when: 'Wed, Dec 16, 2026 · 10:30 AM', booked: 'Dec 10, 2026', ref: 'BK-10311', status: 'Past', payDeposit: false, canCancel: false },
        ],
    waitlist: {
      requests: empty
        ? []
        : [
            { id: 'w1', doctor: 'Dr. Maria Santos', requested: 'Jan 2, 2027', position: 'Position #1' },
            { id: 'w2', doctor: 'Dr. Jose Reyes', requested: 'Jan 3, 2027', position: 'Position #2' },
            { id: 'w3', doctor: 'Dr. Maria Santos', requested: 'Jan 4, 2027', position: 'Position #3' },
          ],
      doctors: empty ? [] : [{ id: 'jose', name: 'Dr. Jose Reyes' }, { id: 'maria', name: 'Dr. Maria Santos' }],
    },
    account: empty ? null : { name: 'Neil Justin Mallari', email: 'neiljustinmallari.work@gmail.com', initials: 'NM' },
    chat: {
      messages: empty
        ? []
        : [
            { id: 'm1', role: 'assistant', text: 'We offer general consultations and follow-up visits. General consultations last 30 minutes and follow-ups last 20 minutes.' },
            { id: 'm2', role: 'user', text: 'What times are open on January 6 for a general consultation?' },
            { id: 'm3', role: 'assistant', text: 'On Wed, Jan 6, 2027, open slots are 9:00 AM and 2:15 PM with Dr. Maria Santos, and 10:30 AM with Dr. Jose Reyes.' },
          ],
      suggestions: ['Clinic services', 'Opening hours', 'Open appointment dates'],
    },
    checkout: empty ? null : { reference: 'BK-10482', deposit: '₱500.00' },
    paymentStatus: empty
      ? null
      : { amount: '₱500.00', status: 'Paid', reference: 'BK-10482', paidAt: 'Jan 6, 2027 · 9:04 AM', doctor: 'Dr. Maria Santos', visit: 'Wed, Jan 6, 2027 · 9:00 AM' },
  };
}

export function patientDemoResponse(url) {
  const state = url.searchParams.get('state') === 'empty' ? 'empty' : 'data';
  return new Response(JSON.stringify(patientDemo(state)), {
    status: 200,
    headers: { 'Content-Type': 'application/json; charset=utf-8', 'Cache-Control': 'no-store' },
  });
}

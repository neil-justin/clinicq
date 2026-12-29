import { TestBed } from '@angular/core/testing';
import { RUNTIME_CONFIG } from '../../core/config/runtime-config';
import { GoogleButton } from './google-button';

const defaultConfig = {
  apiBaseUrl: '',
  googleClientId: 'test-web-client',
  sentryDsn: '',
  environment: 'test',
};

describe('GoogleButton', () => {
  afterEach(() => {
    delete window.google;
  });

  it('shows a disabled explanation when no Google client ID is configured', () => {
    TestBed.configureTestingModule({
      imports: [GoogleButton],
      providers: [{ provide: RUNTIME_CONFIG, useValue: { ...defaultConfig, googleClientId: '' } }],
    });
    const fixture = TestBed.createComponent(GoogleButton);
    fixture.detectChanges();

    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('button')?.disabled).toBe(true);
    expect(element.textContent).toContain('Continue with Google');
  });

  it('styles the Google button like form actions and emits the ID token credential', async () => {
    const state: { callback?: (response: { credential?: string }) => void } = {};
    const prompt = vi.fn(() => state.callback?.({ credential: 'google-id-token' }));
    window.google = {
      accounts: {
        id: {
          initialize: (config) => {
            state.callback = config.callback;
          },
          prompt,
        },
      },
    };
    TestBed.configureTestingModule({
      imports: [GoogleButton],
      providers: [{ provide: RUNTIME_CONFIG, useValue: defaultConfig }],
    });
    const fixture = TestBed.createComponent(GoogleButton);
    const emitted: string[] = [];
    fixture.componentInstance.credential.subscribe((token) => emitted.push(token));
    fixture.detectChanges();

    const element = fixture.nativeElement as HTMLElement;
    const button = element.querySelector('button');
    expect(button?.classList.contains('button-google')).toBe(true);
    expect(button?.textContent).toContain('Continue with Google');
    button?.click();
    await fixture.whenStable();

    expect(prompt).toHaveBeenCalledTimes(1);
    expect(emitted).toEqual(['google-id-token']);
  });
});

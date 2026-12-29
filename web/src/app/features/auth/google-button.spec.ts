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
    expect(element.textContent).toContain('Google sign-in is not configured');
  });

  it('renders the official Google button and emits the ID token credential', async () => {
    const state: { callback?: (response: { credential?: string }) => void } = {};
    const renderButton = vi.fn();
    window.google = {
      accounts: {
        id: {
          initialize: (config) => {
            state.callback = config.callback;
          },
          renderButton,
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
    await fixture.whenStable();

    const element = fixture.nativeElement as HTMLElement;
    expect(renderButton).toHaveBeenCalledTimes(1);
    expect(element.querySelector('.google-button')).not.toBeNull();
    state.callback?.({ credential: 'google-id-token' });
    expect(emitted).toEqual(['google-id-token']);
  });
});

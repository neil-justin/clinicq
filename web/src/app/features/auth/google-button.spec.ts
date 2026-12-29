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

  it('shows a disabled button when no Google client ID is configured', () => {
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

  it('styles the visual button like form actions and renders GIS into the click overlay', async () => {
    const state: { callback?: (response: { credential?: string }) => void } = {};
    const renderButton = vi.fn((parent: HTMLElement, _options?: Record<string, unknown>) => {
      const native = document.createElement('button');
      native.type = 'button';
      native.textContent = 'Continue with Google';
      native.addEventListener('click', () => state.callback?.({ credential: 'google-id-token' }));
      parent.appendChild(native);
    });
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
    expect(element.querySelector('.google-visual')?.textContent).toContain('Continue with Google');
    expect(renderButton).toHaveBeenCalledTimes(1);
    expect(renderButton.mock.calls[0][1]).toMatchObject({ width: 400 });
    element.querySelector<HTMLButtonElement>('.google-overlay button')?.click();
    expect(emitted).toEqual(['google-id-token']);
  });
});

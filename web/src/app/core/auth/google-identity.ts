import { Injectable, inject } from '@angular/core';
import { RUNTIME_CONFIG } from '../config/runtime-config';

export interface GoogleCredentialResponse {
  credential?: string;
}

interface GoogleAccountsId {
  initialize(config: {
    client_id: string;
    callback: (response: GoogleCredentialResponse) => void;
    auto_select?: boolean;
    cancel_on_tap_outside?: boolean;
  }): void;
  renderButton(
    parent: HTMLElement,
    options: {
      theme?: string;
      size?: string;
      shape?: string;
      text?: string;
      logo_alignment?: string;
      width?: number;
    },
  ): void;
}

declare global {
  interface Window {
    google?: {
      accounts?: {
        id?: GoogleAccountsId;
      };
    };
  }
}

/** Loads the official Google Identity Services script and renders its button into an overlay. */
@Injectable({ providedIn: 'root' })
export class GoogleIdentity {
  private readonly clientId = inject(RUNTIME_CONFIG).googleClientId.trim();
  readonly configured = this.clientId.length > 0;
  private scriptLoad: Promise<void> | null = null;

  /** Renders the official GIS button inside the overlay so clicking opens Google's account chooser. */
  async render(parent: HTMLElement, onCredential: (credential: string) => void): Promise<void> {
    if (!this.configured) throw new Error('Google client ID is not configured.');
    await this.loadScript();
    const accountsId = window.google?.accounts?.id;
    if (!accountsId) throw new Error('Google Identity Services did not load.');
    accountsId.initialize({
      client_id: this.clientId,
      callback: (response) => {
        if (response.credential) onCredential(response.credential);
      },
      auto_select: false,
      cancel_on_tap_outside: true,
    });
    parent.replaceChildren();
    const width = Math.min(400, Math.max(240, Math.round(parent.clientWidth || 400)));
    accountsId.renderButton(parent, {
      theme: 'outline',
      size: 'large',
      text: 'continue_with',
      shape: 'rectangular',
      logo_alignment: 'left',
      width,
    });
    const rendered = parent.firstElementChild as HTMLElement | null;
    if (rendered) {
      const scaleX = parent.clientWidth / width;
      const scaleY = parent.clientHeight / 44;
      if (scaleX > 0 && scaleY > 0) {
        rendered.style.transformOrigin = 'center center';
        rendered.style.transform = `scale(${scaleX}, ${scaleY})`;
      }
    }
  }

  private loadScript(): Promise<void> {
    if (window.google?.accounts?.id) return Promise.resolve();
    if (this.scriptLoad) return this.scriptLoad;
    this.scriptLoad = new Promise<void>((resolve, reject) => {
      const script = document.createElement('script');
      script.src = 'https://accounts.google.com/gsi/client?hl=en';
      script.async = true;
      script.defer = true;
      script.dataset['clinicqGoogle'] = 'true';
      script.onload = () => {
        if (window.google?.accounts?.id) resolve();
        else {
          this.scriptLoad = null;
          reject(new Error('Google Identity Services is unavailable.'));
        }
      };
      script.onerror = () => {
        this.scriptLoad = null;
        script.remove();
        reject(new Error('Google Identity Services failed to load.'));
      };
      document.head.appendChild(script);
    });
    return this.scriptLoad;
  }
}

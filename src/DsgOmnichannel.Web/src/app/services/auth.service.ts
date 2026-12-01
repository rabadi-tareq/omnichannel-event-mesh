import { Injectable, PLATFORM_ID, inject } from '@angular/core';
import { isPlatformBrowser } from '@angular/common';

@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly isBrowser = isPlatformBrowser(inject(PLATFORM_ID));
  private tokenPromise?: Promise<string | null>;

  // Fetched once from the Development-only token endpoint and cached.
  getToken(): Promise<string | null> {
    if (!this.isBrowser) {
      return Promise.resolve(null);
    }

    this.tokenPromise ??= fetch('/api/auth/token', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ userId: 'customer-001' })
    })
      .then(response => (response.ok ? response.json() : null))
      .then(body => (body?.access_token as string | undefined) ?? null)
      .catch(() => null)
      .then(token => {
        if (!token) {
          this.tokenPromise = undefined;
        }
        return token;
      });

    return this.tokenPromise;
  }
}

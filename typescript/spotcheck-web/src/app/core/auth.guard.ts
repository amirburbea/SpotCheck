import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { WebOidcAuthService } from './web-oidc-auth.service';

export const RETURN_URL_KEY: string = 'spotcheck_web_return_url';

export const authGuard: CanActivateFn = async (_route, state) => {
  const oidc = inject(WebOidcAuthService);
  const router = inject(Router);

  await oidc.init();
  if (oidc.isSignedIn()) {
    return true;
  }

  try {
    if (state.url && !state.url.startsWith('/login') && !state.url.startsWith('/callback')) {
      window.sessionStorage.setItem(RETURN_URL_KEY, state.url);
    }
  } catch {
    // Ignore storage restrictions
  }

  return router.createUrlTree(['/login']);
};

import { bootstrapApplication } from '@angular/platform-browser';
import { appConfig } from './app/app.config';
import { App } from './app/app';
import { NativeBridgeService } from './app/core/native-bridge.service';

const providers = [...appConfig.providers];
if (typeof window !== 'undefined' && 'spotcheckHost' in window) {
  providers.push(NativeBridgeService);
}

bootstrapApplication(App, { ...appConfig, providers }).catch((err) => console.error(err));

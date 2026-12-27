import { Routes } from '@angular/router';
import { GymBuilderComponent } from './features/gym-builder/gym-builder.component';

export const routes: Routes = [
  { path: '', component: GymBuilderComponent },
  { path: '**', redirectTo: '' },
];

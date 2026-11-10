import { RosterPage } from '../../pages/roster/RosterPage';
import { CreateBookingPanel } from './CreateBookingPanel';

export function CreateBookingRoute() {
  return (
    <>
      <RosterPage />
      <CreateBookingPanel />
    </>
  );
}

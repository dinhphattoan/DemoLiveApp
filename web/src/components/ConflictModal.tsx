import { useMemo } from 'react';
import {
  Button,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  List,
  ListItem,
  ListItemText,
  Typography,
} from '@mui/material';
import type { Conflict, DeadlineDate } from '../api/types';

export function ConflictModal({
  open,
  variant,
  conflicts = [],
  dates = [],
  onClose,
}: {
  open: boolean;
  variant: 'clash' | 'deadline';
  conflicts?: Conflict[];
  dates?: DeadlineDate[];
  onClose: () => void;
}) {
  const details = useMemo(() => variant === 'clash'
    ? conflicts.map((item) => ({
        key: `${item.bookId}-${item.date}-${item.otherReferenceNumber}`,
        primary: `${item.bookTitle} · ${item.date} · ${item.startTime.slice(0, 5)}–${item.endTime.slice(0, 5)}`,
        secondary: `Conflicts with ${item.otherReferenceNumber}${item.otherUserName ? ` · ${item.otherUserName}` : ''}`,
      }))
    : dates.map((item) => ({
        key: `${item.bookId ?? 'book'}-${item.date}-${item.deadlineUtc ?? ''}`,
        primary: `${item.bookTitle ? `${item.bookTitle} · ` : ''}${item.date}${item.startTime ? ` · ${item.startTime.slice(0, 5)}${item.endTime ? `–${item.endTime.slice(0, 5)}` : ''}` : ''}`,
        secondary: item.deadlineUtc ? `Cancellation deadline: ${new Date(item.deadlineUtc).toLocaleString()}` : 'This date is inside the cancellation deadline.',
      })),
  [conflicts, dates, variant]);

  return (
    <Dialog open={open} onClose={onClose} fullWidth maxWidth="sm" aria-labelledby="conflict-modal-title">
      <DialogTitle id="conflict-modal-title">Nothing was saved</DialogTitle>
      <DialogContent dividers>
        <Typography color="text.secondary">
          {variant === 'clash'
            ? 'Some selected dates overlap another active booking. Choose different dates or times.'
            : 'These dates are inside the cancellation deadline. Choose later dates to continue.'}
        </Typography>
        {details.length > 0 && (
          <List dense>
            {details.map((item) => (
              <ListItem key={item.key} divider>
                <ListItemText primary={item.primary} secondary={item.secondary} />
              </ListItem>
            ))}
          </List>
        )}
      </DialogContent>
      <DialogActions>
        <Button onClick={onClose} variant="contained">OK</Button>
      </DialogActions>
    </Dialog>
  );
}

import { Drawer, useMediaQuery, useTheme } from '@mui/material';
import type { PropsWithChildren } from 'react';

export function SlidePanel({
  open,
  titleId,
  onClose,
  children,
}: PropsWithChildren<{
  open: boolean;
  titleId: string;
  onClose: () => void;
}>) {
  const theme = useTheme();
  const mobile = useMediaQuery(theme.breakpoints.down('sm'));
  return (
    <Drawer
      anchor="right"
      open={open}
      onClose={onClose}
      ModalProps={{ keepMounted: true }}
      slotProps={{ paper: { 'aria-labelledby': titleId } }}
      sx={{
        '& .MuiDrawer-paper': {
          width: mobile ? '100%' : { sm: '60vw', md: '30vw' },
          maxWidth: '100vw',
          boxSizing: 'border-box',
          overflowY: 'auto',
        },
      }}
    >
      {children}
    </Drawer>
  );
}

import { createTheme } from '@mui/material/styles';

export const theme = createTheme({
  palette: {
    mode: 'light',
    primary: { main: '#165d59', dark: '#104541', light: '#e5f2ef' },
    secondary: { main: '#c27b3d' },
    background: { default: '#f5f7f6', paper: '#ffffff' },
    text: { primary: '#20312f', secondary: '#637571' },
    success: { main: '#26734d' },
    warning: { main: '#a65b16' },
    error: { main: '#b33f3f' },
    divider: '#dce5e2',
  },
  shape: { borderRadius: 12 },
  typography: {
    fontFamily: '"Inter", "Segoe UI", "Roboto", sans-serif',
    h1: { fontSize: '2rem', fontWeight: 700, letterSpacing: '-0.035em' },
    h2: { fontSize: '1.5rem', fontWeight: 700, letterSpacing: '-0.025em' },
    h3: { fontSize: '1.2rem', fontWeight: 650 },
    button: { textTransform: 'none', fontWeight: 650 },
  },
  components: {
    MuiButton: { styleOverrides: { root: { borderRadius: 9, minHeight: 40 } } },
    MuiCard: { styleOverrides: { root: { border: '1px solid #e4ebe8', boxShadow: '0 4px 20px #173a3210' } } },
    MuiPaper: { styleOverrides: { rounded: { borderRadius: 14 } } },
    MuiOutlinedInput: { styleOverrides: { root: { backgroundColor: '#fff' } } },
  },
});

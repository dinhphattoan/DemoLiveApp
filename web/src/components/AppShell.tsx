import { useState } from 'react';
import {
  Alert,
  AppBar,
  Avatar,
  Box,
  Button,
  CircularProgress,
  Divider,
  Drawer,
  IconButton,
  List,
  ListItemButton,
  ListItemIcon,
  ListItemText,
  Menu,
  MenuItem,
  Snackbar,
  Toolbar,
  Tooltip,
  Typography,
  useMediaQuery,
} from '@mui/material';
import {
  AccountBalanceWalletOutlined,
  AdminPanelSettingsOutlined,
  AutoStoriesRounded,
  CalendarMonthOutlined,
  HistoryOutlined,
  MenuRounded,
  PersonOutlineRounded,
  AddRounded,
  LogoutRounded,
} from '@mui/icons-material';
import { NavLink, Outlet, useLocation, useNavigate } from 'react-router-dom';
import { hasRole, useAuth } from '../auth/auth';
import { theme } from '../theme/theme';

const drawerWidth = 250;
const navigation = [
  { label: 'Library roster', path: '/roster', icon: <CalendarMonthOutlined />, role: 'all' },
  { label: 'My history', path: '/history', icon: <HistoryOutlined />, role: 'all' },
  { label: 'Balance', path: '/balance', icon: <AccountBalanceWalletOutlined />, role: 'community' },
  { label: 'My profile', path: '/profile', icon: <PersonOutlineRounded />, role: 'all' },
] as const;
const adminNavigation = [
  { label: 'Finance', path: '/admin/finance' },
  { label: 'Rules & books', path: '/admin/rules' },
  { label: 'Accounts', path: '/admin/accounts' },
];

export function AppShell() {
  const { user, signOut } = useAuth();
  const location = useLocation();
  const navigate = useNavigate();
  const isMobile = useMediaQuery(theme.breakpoints.down('md'));
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [userMenuAnchor, setUserMenuAnchor] = useState<HTMLElement | null>(null);
  const [logoutBusy, setLogoutBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const community = hasRole(user, 'Community');
  const admin = hasRole(user, 'Admin');

  async function logout() {
    setLogoutBusy(true);
    setError(null);
    try {
      await signOut();
      navigate('/login', { replace: true });
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : 'Unable to sign out.');
    } finally {
      setLogoutBusy(false);
      setUserMenuAnchor(null);
    }
  }

  function createBooking() {
    const query = location.pathname.startsWith('/roster') ? location.search : '';
    navigate(`/roster/new${query}`);
  }

  const navContent = (
    <Box className="sidebar-content">
      <Box sx={{ px: 2.5, py: 2 }}>
        <Typography variant="caption" color="text.secondary" sx={{ fontWeight: 700, letterSpacing: '0.11em' }}>WORKSPACE</Typography>
      </Box>
      <List disablePadding>
        {navigation
          .filter((entry) => entry.role !== 'community' || community)
          .map((entry) => (
            <ListItemButton
              key={entry.path}
              component={NavLink}
              to={entry.path}
              onClick={() => setDrawerOpen(false)}
              className="nav-link"
              sx={{ mx: 1.25, mb: 0.5, borderRadius: 2, '&.active': { bgcolor: 'primary.light', color: 'primary.dark' } }}
            >
              <ListItemIcon sx={{ minWidth: 40, color: 'inherit' }}>{entry.icon}</ListItemIcon>
              <ListItemText primary={entry.label} />
            </ListItemButton>
          ))}
      </List>
      {admin && (
        <>
          <Divider sx={{ mx: 2, my: 2 }} />
          <Box sx={{ px: 2.5, pb: 1 }}>
            <Typography variant="caption" color="text.secondary" sx={{ fontWeight: 700, letterSpacing: '0.11em' }}>ADMINISTRATION</Typography>
          </Box>
          <List disablePadding>
            {adminNavigation.map((entry) => (
              <ListItemButton
                key={entry.path}
                component={NavLink}
                to={entry.path}
                onClick={() => setDrawerOpen(false)}
                className="nav-link"
                sx={{ mx: 1.25, mb: 0.5, borderRadius: 2, '&.active': { bgcolor: 'primary.light', color: 'primary.dark' } }}
              >
                <ListItemIcon sx={{ minWidth: 40, color: 'inherit' }}><AdminPanelSettingsOutlined /></ListItemIcon>
                <ListItemText primary={entry.label} />
              </ListItemButton>
            ))}
          </List>
        </>
      )}
      <Box className="sidebar-footer">
        <Divider sx={{ mb: 1.5 }} />
        <Typography variant="caption" color="text.secondary">A little more time for books.</Typography>
      </Box>
    </Box>
  );

  return (
    <Box className="app-shell">
      <AppBar position="fixed" elevation={0} className="app-header">
        <Toolbar className="app-toolbar">
          {isMobile && (
            <IconButton aria-label="Open navigation" onClick={() => setDrawerOpen(true)} edge="start" sx={{ mr: 1 }}>
              <MenuRounded />
            </IconButton>
          )}
          {community && (
            <Button className="global-create" variant="contained" startIcon={<AddRounded />} onClick={createBooking}>
              Create booking
            </Button>
          )}
          <Box className="header-brand" component={NavLink} to="/roster">
            <AutoStoriesRounded color="primary" />
            <Typography variant="h6" sx={{ fontWeight: 800, letterSpacing: '-0.045em' }}>LibraryLoop</Typography>
          </Box>
          <Box sx={{ flex: 1 }} />
          <Tooltip title={`Signed in as ${user?.name ?? ''}`}>
            <Button
              color="inherit"
              onClick={(event) => setUserMenuAnchor(event.currentTarget)}
              startIcon={<Avatar sx={{ width: 30, height: 30, bgcolor: 'primary.main', fontSize: 13 }}>{user?.name.slice(0, 1).toUpperCase()}</Avatar>}
              sx={{ textTransform: 'none', minWidth: 0, px: 1, gap: 0.5 }}
            >
              <Box sx={{ display: { xs: 'none', sm: 'block' }, textAlign: 'left', lineHeight: 1.2 }}>
                <Typography variant="body2" sx={{ fontWeight: 700 }}>{user?.name}</Typography>
                <Typography variant="caption" color="text.secondary">{admin ? 'Administrator' : 'Community member'}</Typography>
              </Box>
            </Button>
          </Tooltip>
          <Menu anchorEl={userMenuAnchor} open={Boolean(userMenuAnchor)} onClose={() => setUserMenuAnchor(null)}>
            <MenuItem onClick={() => { setUserMenuAnchor(null); navigate('/profile'); }}>
              <PersonOutlineRounded fontSize="small" sx={{ mr: 1 }} /> Profile
            </MenuItem>
            <MenuItem onClick={() => void logout()} disabled={logoutBusy}>
              {logoutBusy ? <CircularProgress size={16} sx={{ mr: 1 }} /> : <LogoutRounded fontSize="small" sx={{ mr: 1 }} />}
              Sign out
            </MenuItem>
          </Menu>
        </Toolbar>
      </AppBar>
      <Box component="nav" aria-label="Main navigation">
        {isMobile ? (
          <Drawer
            variant="temporary"
            open={drawerOpen}
            onClose={() => setDrawerOpen(false)}
            ModalProps={{ keepMounted: true }}
            sx={{ '& .MuiDrawer-paper': { width: drawerWidth, border: 0 } }}
          >
            <Box className="mobile-drawer-brand"><AutoStoriesRounded color="primary" /><Typography sx={{ fontWeight: 800 }}>LibraryLoop</Typography></Box>
            {navContent}
          </Drawer>
        ) : (
          <Drawer
            variant="permanent"
            sx={{ width: drawerWidth, flexShrink: 0, '& .MuiDrawer-paper': { width: drawerWidth, boxSizing: 'border-box', top: 72, height: 'calc(100% - 72px)', border: 0, borderRight: '1px solid #e4ebe8' } }}
          >
            {navContent}
          </Drawer>
        )}
      </Box>
      <Box component="main" className="main-content" sx={{ ml: { md: `${drawerWidth}px` }, pt: '72px' }}>
        <Box className="page-width page-container">
          {error && <Alert severity="error" onClose={() => setError(null)} sx={{ mb: 2 }}>{error}</Alert>}
          <Outlet />
        </Box>
      </Box>
      <Snackbar open={Boolean(error)} autoHideDuration={6000} onClose={() => setError(null)} message={error ?? ''} />
    </Box>
  );
}

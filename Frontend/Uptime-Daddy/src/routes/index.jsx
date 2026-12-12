import { lazy, Suspense, useEffect } from "react";
import { BrowserRouter, Routes, Route, Navigate, useLocation, useNavigate } from "react-router-dom";
import { hasAuthToken, localReturn, LINK, RETURN } from "../util/auth";

const PrivateLayout = lazy(() => import("../PrivateLayout"));
const Login = lazy(() => import("../pages/login/login"));
const Callback = lazy(() => import("../pages/auth/MercantecCallback"));
const Dashboard = lazy(() => import("../App"));
const Settings = lazy(() => import("../pages/settings"));
const Team = lazy(() => import("../Team"));
const PublicBoard = lazy(() => import("../pages/publicBoard/PublicBoardPage"));
const Builder = lazy(() => import("../pages/dashboardBuilder/DashboardBuilderPage"));
const Operations = lazy(() => import("../operations/OperationsPage"));
const Developers = lazy(() => import("../pages/developers"));
const Developer = lazy(() => import("../pages/developers/DeveloperDetailPage"));

function RedirectLogin() {
  const { pathname, search, hash } = useLocation();
  const navigate = useNavigate();
  useEffect(() => {
    sessionStorage.setItem(RETURN, localReturn(pathname + search + hash));
    navigate("/login", { replace: true });
  }, [navigate, pathname, search, hash]);
  return null;
}

function PrivateRoute() {
  if (!hasAuthToken()) return <RedirectLogin/>;
  if (sessionStorage.getItem(LINK)) return <Navigate to="/auth/mercantec/callback" replace/>;
  return <PrivateLayout/>;
}

function LoginRoute() {
  return hasAuthToken() ? <Navigate to="/" replace/> : <Login/>;
}

const publicHost = (import.meta.env.VITE_PUBLIC_HOST || "").split(":")[0].toLowerCase();
const byDomain = publicHost && ![publicHost, "localhost", "127.0.0.1", "[::1]"].includes(location.hostname);

export default function Router() {
  return <BrowserRouter>
    <Suspense fallback={<div className="ud-loading" role="status">Indlæser…</div>}>
      <Routes>
        <Route path="/login" element={<LoginRoute/>}/>
        <Route path="/register" element={<Navigate to="/login" replace/>}/>
        <Route path="/auth/mercantec/callback" element={<Callback/>}/>
        <Route path="/b/:boardId" element={<PublicBoard/>}/>
        {byDomain && <Route path="/" element={<PublicBoard/>}/>}
        <Route element={<PrivateRoute/>}>
          {!byDomain && <Route path="/" element={<Dashboard/>}/>}
          <Route path="/monitors" element={<Dashboard list/>}/>
          <Route path="/monitors/:monitorId" element={<Dashboard list/>}/>
          <Route path="/settings" element={<Settings/>}/>
          <Route path="/workspace" element={<Team/>}/>
          <Route path="/join/:token" element={<Team/>}/>
          <Route path="/dashboard-builder" element={<Builder/>}/>
          {["/incidents", "/incidents/:incidentId", "/inbox", "/on-call", "/maintenance"].map(path =>
            <Route key={path} path={path} element={<Operations/>}/>)}
          <Route path="/developers" element={<Developers/>}/>
          <Route path="/developers/:slug" element={<Developer/>}/>
        </Route>
        <Route path="*" element={<Navigate to="/" replace/>}/>
      </Routes>
    </Suspense>
  </BrowserRouter>;
}

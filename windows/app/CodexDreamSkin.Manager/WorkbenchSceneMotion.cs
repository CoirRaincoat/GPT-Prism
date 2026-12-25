namespace CodexDreamSkin.Manager;

// Keep navigation and visibility changes on the workbench's existing clock.
// A replacement request starts from the current frame and owns completion,
// including when it reverses before the first timer tick.
internal sealed class WorkbenchSceneMotion
{
  private readonly Control _owner;
  private readonly MainForm.Motion _motion;
  private readonly Action<float> _render;
  private Action? _completed;
  private float _target;
  private long _request;

  public WorkbenchSceneMotion(Control owner, Action<float> render, float initial = 0)
  {
    _owner = owner;
    _render = render;
    _motion = new MainForm.Motion(owner, Render, easeInOut: true);
    _motion.Snap(_target = initial);
  }

  public float Current => _motion.Current;

  public void Snap(bool shown, Action? completed = null) => To(shown, 0, completed);

  public void To(bool shown, int milliseconds = 180, Action? completed = null)
  {
    if (_owner.Disposing || _owner.IsDisposed) return;
    _request++;
    _completed = completed;
    _target = shown ? 1 : 0;
    // Motion intentionally skips repaint for unchanged values or absent
    // handles. Layout and modal results must still settle synchronously.
    bool silent = Current == _target || !_owner.IsHandleCreated;
    if (silent || milliseconds <= 0 || !_owner.Visible || !MainForm.MotionEnabled)
    {
      _motion.Snap(_target);
      if (silent) Render();
    }
    else _motion.To(_target, milliseconds);
  }

  private void Render()
  {
    if (_request == 0 || _owner.Disposing || _owner.IsDisposed) return;
    long request = _request;
    _render(Current);
    if (request != _request || Current != _target || _owner.Disposing || _owner.IsDisposed) return;
    var completed = _completed;
    _completed = null;
    completed?.Invoke();
  }
}

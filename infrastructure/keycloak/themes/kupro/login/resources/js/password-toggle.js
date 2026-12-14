// Tab goes from a password straight to the next field or the submit button, not to the "show password" eye
// (docs/design-guide.md, Sign-in pages). The eye still works with a mouse, touch and screen readers.
document.addEventListener('DOMContentLoaded', () => {
  for (const toggle of document.querySelectorAll('[data-password-toggle]')) toggle.tabIndex = -1;
});

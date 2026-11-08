#include "Theme.h"
#include <QApplication>
#include <QFont>
#include <QPalette>

void applyTheme(QApplication &app)
{
    app.setStyle("Fusion");
    app.setFont(QFont("Microsoft YaHei UI", 10));
    QPalette palette;
    palette.setColor(QPalette::Window, QColor("#F5F7FB"));
    palette.setColor(QPalette::WindowText, QColor("#1E293B"));
    palette.setColor(QPalette::Base, Qt::white);
    palette.setColor(QPalette::Text, QColor("#1E293B"));
    palette.setColor(QPalette::Button, Qt::white);
    palette.setColor(QPalette::ButtonText, QColor("#334155"));
    palette.setColor(QPalette::Highlight, QColor("#DBEAFE"));
    palette.setColor(QPalette::HighlightedText, QColor("#1E3A8A"));
    app.setPalette(palette);
    app.setStyleSheet(R"(
        QMainWindow, QDialog { background: #F5F7FB; }
        QLabel { color: #1E293B; background: transparent; }
        QLabel[role="muted"] { color: #475569; }
        QLabel[role="title"] { font-size: 26px; font-weight: 700; }
        QLabel[role="metric"] { font-size: 22px; font-weight: 600; }
        QLabel[role="errorMetric"] { font-size: 22px; font-weight: 600; color: #B91C1C; }
        QLabel[role="emptyTitle"] { font-size: 20px; font-weight: 600; }
        QLabel[role="error"] { color: #B91C1C; }
        QFrame[role="card"] { background: white; border: 1px solid #E2E8F0; border-radius: 10px; }
        QWidget#sidebar { background: white; border-right: 1px solid #E2E8F0; }
        QPushButton { color: #334155; background: white; border: 2px solid #CBD5E1; border-radius: 6px; padding: 8px 14px; min-height: 20px; }
        QPushButton:hover { background: #F1F5F9; border-color: #94A3B8; }
        QPushButton:pressed { background: #E2E8F0; }
        QPushButton:focus, QLineEdit:focus, QPlainTextEdit:focus, QSpinBox:focus, QComboBox:focus { border: 2px solid #2563EB; }
        QPushButton:disabled { color: #64748B; background: #F1F5F9; border-color: #E2E8F0; }
        QPushButton[role="primary"] { background: #2563EB; border-color: #2563EB; color: white; font-weight: 600; }
        QPushButton[role="primary"]:hover { background: #1D4ED8; }
        QPushButton[role="primary"]:pressed { background: #1E40AF; }
        QPushButton[role="primary"]:disabled { background: #CBD5E1; border-color: #CBD5E1; color: #475569; }
        QPushButton[role="nav"] { text-align: left; padding: 10px 12px; border: 2px solid transparent; background: transparent; }
        QPushButton[role="nav"]:checked { background: #EFF6FF; color: #1D4ED8; font-weight: 600; }
        QPushButton[role="nav"]:hover { background: #F1F5F9; }
        QPushButton[role="nav"]:focus { border: 2px solid #2563EB; }
        QLineEdit, QPlainTextEdit, QComboBox, QSpinBox { color: #1E293B; background: white; border: 2px solid #CBD5E1; border-radius: 6px; padding: 7px 9px; selection-background-color: #DBEAFE; selection-color: #1E3A8A; }
        QLineEdit:disabled { background: #F1F5F9; color: #64748B; }
        QLineEdit[role="detailValue"], QLineEdit[role="errorValue"] { background: transparent; border: 2px solid transparent; padding: 1px 4px; border-radius: 3px; }
        QLineEdit[role="errorValue"] { color: #B91C1C; }
        QLineEdit[role="detailValue"]:focus, QLineEdit[role="errorValue"]:focus { border-color: #2563EB; }
        QToolButton { color: #334155; background: transparent; border: 2px solid transparent; border-radius: 4px; padding: 3px 6px; }
        QToolButton:hover { background: #F1F5F9; }
        QToolButton:pressed { background: #E2E8F0; }
        QToolButton:focus { border-color: #2563EB; }
        QToolButton:disabled { color: #64748B; }
        QScrollArea, QScrollArea > QWidget > QWidget { background: transparent; }
        QTableView { background: white; border: 0; gridline-color: #F1F5F9; selection-background-color: #EFF6FF; selection-color: #1E293B; outline: 0; }
        QTableView::item { border-bottom: 1px solid #F1F5F9; padding: 8px 12px; }
        QTableView::item:focus { border: 1px solid #2563EB; }
        QHeaderView::section { background: #F8FAFC; color: #475569; padding: 13px 12px; border: 0; border-bottom: 1px solid #E2E8F0; text-align: left; }
        QPlainTextEdit[role="details"] { background: transparent; border: 2px solid transparent; padding: 0; }
        QPlainTextEdit[role="details"]:focus { border-color: #2563EB; }
        QProgressBar { border: 0; background: #E2E8F0; border-radius: 3px; min-height: 6px; max-height: 6px; }
        QProgressBar::chunk { background: #2563EB; border-radius: 3px; }
        QCheckBox { color: #334155; spacing: 8px; }
        QMenu { background: white; color: #334155; border: 1px solid #CBD5E1; padding: 4px; }
        QMenu::item { padding: 7px 24px; }
        QMenu::item:selected { color: #1E3A8A; background: #EFF6FF; }
        QMenu::item:disabled { color: #64748B; }
        QMenu::separator { height: 1px; background: #E2E8F0; margin: 4px 8px; }
        QToolTip { color: #1E293B; background: white; border: 1px solid #CBD5E1; padding: 6px; }
    )");
}
